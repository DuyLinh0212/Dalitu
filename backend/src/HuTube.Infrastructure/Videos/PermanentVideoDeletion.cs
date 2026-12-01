using HuTube.Application.Rbac;
using HuTube.Application.Storage;
using HuTube.Application.Videos;
using HuTube.Domain.Videos;
using HuTube.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HuTube.Infrastructure.Videos;

public sealed class PermanentVideoDeletion(
    HuTubeDbContext db, IObjectStorage storage, RbacService rbac, TimeProvider clock, ILogger<PermanentVideoDeletion> logger)
{
    public async Task<IReadOnlyList<PermanentVideoDeletionResult>> DeleteAsync(Guid actorId, Guid[] videoIds, CancellationToken ct)
    {
        var results = new List<PermanentVideoDeletionResult>(videoIds.Length);
        foreach (var videoId in videoIds.Distinct())
        {
            try
            {
                var deleted = await ClaimAsync(actorId, videoId, ct) && await PurgeAsync(actorId, videoId, ct);
                results.Add(new(videoId, deleted ? "deleted" : "already_absent"));
            }
            catch (ObjectStorageException ex)
            {
                logger.LogWarning("Media deletion failed for video {VideoId}: {Reason}", videoId, ex.Message);
                results.Add(new(videoId, "storage_failed"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Permanent deletion failed for video {VideoId}", videoId);
                results.Add(new(videoId, "failed"));
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
        return results;
    }

    private async Task<bool> ClaimAsync(Guid actorId, Guid videoId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockVideoAsync(db, videoId, ct);
        var video = await db.Videos.SingleOrDefaultAsync(v => v.VideoId == videoId, ct);
        if (video == null) return false;
        if (!video.MediaPurgeStartedAt.HasValue)
        {
            db.Attach(video);
            video.MediaPurgeStartedAt = video.UpdatedAt = clock.GetUtcNow();
            await rbac.LogAuditAsync(new AuditLogEntry(actorId, "admin.video.permanent_delete.started", "video", videoId), ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task<bool> PurgeAsync(Guid actorId, Guid videoId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockVideoAsync(db, videoId, ct);
        var video = await db.Videos.AsNoTracking().SingleOrDefaultAsync(v => v.VideoId == videoId, ct);
        if (video == null) return false;

        var registeredRenditions = await db.VideoRenditions.Where(r => r.VideoId == videoId).Select(r => r.FileUrl).ToListAsync(ct);
        var storedRenditions = await storage.ListVideoRenditionPathsAsync(videoId, ct);
        var paths = registeredRenditions.Concat(storedRenditions).Append(video.VideoUrl).Append(video.ThumbnailUrl)
            .OfType<string>().Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var ownedPaths = new List<string>();
        var renditionFolder = $"/video-renditions/{videoId:N}/";
        foreach (var path in paths)
        {
            await LockAsync(db, $"media:{path}", ct);
            // A legacy S3 URL can refer to the same rendition as its r2:// path.
            var folderIndex = path.IndexOf(renditionFolder, StringComparison.Ordinal);
            var suffix = folderIndex >= 0 ? path[folderIndex..].Split('?', 2)[0] : "";
            var hasSuffix = suffix.Length > 0;
            var signedSuffix = suffix + "?";
            if (!await db.Videos.AnyAsync(v => v.VideoId != videoId && (v.VideoUrl == path || v.ThumbnailUrl == path
                    || (hasSuffix && (v.VideoUrl.EndsWith(suffix) || v.VideoUrl.Contains(signedSuffix)
                        || (v.ThumbnailUrl != null && (v.ThumbnailUrl.EndsWith(suffix) || v.ThumbnailUrl.Contains(signedSuffix)))))), ct)
                && !await db.VideoRenditions.AnyAsync(r => r.VideoId != videoId && (r.FileUrl == path
                    || (hasSuffix && (r.FileUrl.EndsWith(suffix) || r.FileUrl.Contains(signedSuffix)))), ct))
                ownedPaths.Add(path);
        }

        if (video.StorageBillingOwnerUserId is Guid billingOwnerId)
            await LockAsync(db, $"plan-storage:{billingOwnerId}", ct);
        await LockAsync(db, $"quota:{video.ChannelId}", ct);
        await RemoveModerationReferencesAsync(videoId, ct);
        await db.Videos.Where(v => v.VideoId == videoId).ExecuteDeleteAsync(ct);
        var activeStorage = await db.Videos.Where(v => v.ChannelId == video.ChannelId && v.Status != "deleted" && v.MediaPurgedAt == null)
            .SumAsync(v => (long?)v.FileSize, ct) ?? 0;
        var now = clock.GetUtcNow();
        await db.ChannelQuotas.Where(q => q.ChannelId == video.ChannelId).ExecuteUpdateAsync(update => update
            .SetProperty(q => q.StorageUsed, activeStorage).SetProperty(q => q.UpdatedAt, now), ct);
        await rbac.LogAuditAsync(new AuditLogEntry(actorId, "admin.video.permanent_delete.completed", "video", videoId), ct);
        // Check every foreign key before making irreversible requests to storage.
        await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS ALL IMMEDIATE", ct);
        foreach (var path in ownedPaths)
            await storage.DeleteOwnedFileAsync(path, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task RemoveModerationReferencesAsync(Guid videoId, CancellationToken ct)
    {
        var comments = db.Comments.Where(c => c.VideoId == videoId).Select(c => c.CommentId);
        var reports = db.Reports.Where(r => r.VideoId == videoId || (r.CommentId.HasValue && comments.Contains(r.CommentId.Value)));
        var reportIds = reports.Select(r => r.ReportId);
        var cases = db.ModerationCases.Where(c => c.VideoId == videoId || (c.ReportId.HasValue && reportIds.Contains(c.ReportId.Value))
            || (c.TargetType == "video" && c.TargetId == videoId)
            || (c.TargetType == "comment" && c.TargetId.HasValue && comments.Contains(c.TargetId.Value)));
        var caseIds = cases.Select(c => c.ModerationCaseId);
        await db.ChannelStrikes.Where(s => s.SourceModerationCaseId.HasValue && caseIds.Contains(s.SourceModerationCaseId.Value))
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.SourceModerationCaseId, (Guid?)null), ct);
        await db.ChannelStrikes.Where(s => s.SourceReportId.HasValue && reportIds.Contains(s.SourceReportId.Value))
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.SourceReportId, (Guid?)null), ct);
        await db.Appeals.Where(a => a.ModerationCaseId.HasValue && caseIds.Contains(a.ModerationCaseId.Value))
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.ModerationCaseId, (Guid?)null), ct);
        var now = clock.GetUtcNow();
        await db.Appeals.Where(a => (a.Status == AppealStatuses.Pending || a.Status == AppealStatuses.Reviewing || a.Status == "escalated")
                && ((a.TargetType == AppealTargetTypes.Video && a.TargetId == videoId)
                    || (a.TargetType == AppealTargetTypes.Comment && comments.Contains(a.TargetId))))
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.Status, AppealStatuses.Cancelled)
                .SetProperty(a => a.ReviewNote, "Nội dung đích đã bị xóa vĩnh viễn.").SetProperty(a => a.ResolvedAt, now)
                .SetProperty(a => a.UpdatedAt, now).SetProperty(a => a.ClaimId, (Guid?)null)
                .SetProperty(a => a.ClaimExpiresAt, (DateTimeOffset?)null), ct);
        await cases.ExecuteDeleteAsync(ct);
        await reports.ExecuteDeleteAsync(ct);
    }

    internal static Task LockVideoAsync(HuTubeDbContext db, Guid videoId, CancellationToken ct) => LockAsync(db, $"purge:{videoId}", ct);

    private static Task LockAsync(HuTubeDbContext db, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
}
