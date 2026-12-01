using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HuTube.Application.Auth;
using HuTube.Application.Storage;
using HuTube.Application.Videos;
using HuTube.Domain.Channels;
using HuTube.Domain.Rbac;
using HuTube.Domain.Videos;
using HuTube.Infrastructure.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HuTube.IntegrationTests;

public sealed class PermanentVideoDeletionTestFactory : AuthApiFactory
{
    internal const string ElevatedPassword = "test-only-permanent-delete-password";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("VideoDeletion:PasswordHash", new PasswordService().Hash(ElevatedPassword));
    }
}

public sealed class PermanentVideoDeletionTests(PermanentVideoDeletionTestFactory factory) : IClassFixture<PermanentVideoDeletionTestFactory>
{
    private const string Endpoint = "/api/v1/admin/videos/permanent-delete";

    [Fact]
    public async Task RequiresBothCredentialsAndRetriesOnlyTheUnfinishedVideo()
    {
        var (super, superId) = await LoginAsync(SystemRoles.SuperAdmin);
        using var superClient = super;
        var (admin, _) = await LoginAsync(SystemRoles.Admin);
        using var adminClient = admin;
        var channel = new Channel { Name = "Purge test", Handle = "purge-test", OwnerUserId = superId };
        var first = NewVideo("First", "a-first", null);
        var retry = NewVideo("Retry", "m-source", "z-thumbnail");
        var orphanPath = $"r2://hutube/video-renditions/{first.VideoId:N}/orphan.mp4";
        var sharedPath = $"r2://hutube/video-renditions/{first.VideoId:N}/shared.mp4";
        var retained = NewVideo("Retained", $"https://example.r2.cloudflarestorage.com/hutube/video-renditions/{first.VideoId:N}/shared.mp4?signature=test", null);
        var rendition = new VideoRendition { VideoId = retry.VideoId, QualityLabel = "360p", FileUrl = "a-rendition", Status = "ready", Width = 640, Height = 360, FileSize = 5 };
        foreach (var key in new[] { first.VideoUrl, retry.VideoUrl, retry.ThumbnailUrl!, rendition.FileUrl, orphanPath, sharedPath })
            factory.Storage.Objects[key] = [1];

        await using (var db = factory.CreateDb())
        {
            db.Channels.Add(channel);
            await db.SaveChangesAsync();
            db.Videos.AddRange(first, retry, retained);
            await db.SaveChangesAsync();
            var violationId = await db.ViolationTypes.Select(v => v.ViolationTypeId).FirstAsync();
            var report = new Report { UserId = superId, VideoId = retry.VideoId, ViolationTypeId = violationId, Description = "Purge test report" };
            db.VideoRenditions.Add(rendition);
            db.Reports.Add(report);
            await db.SaveChangesAsync();
            db.ModerationCases.Add(new ModerationCase { ReportId = report.ReportId, CaseType = "report_review" });
            await db.SaveChangesAsync();
        }

        var ids = new[] { first.VideoId, retry.VideoId };
        var elevated = PermanentVideoDeletionTestFactory.ElevatedPassword;
        using var guest = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(Endpoint, new { videoIds = ids, password = elevated })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminClient.PostAsJsonAsync(Endpoint, new { videoIds = ids, password = elevated })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await superClient.PostAsJsonAsync(Endpoint, new { videoIds = ids, password = "incorrect" })).StatusCode);
        Assert.Equal(6, factory.Storage.Objects.Count);

        factory.Storage.BeforeDelete = path => path == retry.VideoUrl
            ? Task.FromException(new ObjectStorageException("Simulated R2 failure")) : Task.CompletedTask;
        var response = await superClient.PostAsJsonAsync(Endpoint, new { videoIds = ids, password = elevated });
        response.EnsureSuccessStatusCode();
        var firstResults = await response.Content.ReadFromJsonAsync<PermanentVideoDeletionResult[]>();
        Assert.NotNull(firstResults);
        Assert.Equal([new(first.VideoId, "deleted"), new(retry.VideoId, "storage_failed")], firstResults);
        Assert.False(factory.Storage.Objects.ContainsKey(orphanPath));
        Assert.False(factory.Storage.Objects.ContainsKey(rendition.FileUrl));
        await using (var db = factory.CreateDb())
        {
            Assert.False(await db.Videos.AnyAsync(v => v.VideoId == first.VideoId));
            Assert.NotNull(await db.Videos.Where(v => v.VideoId == retry.VideoId).Select(v => v.MediaPurgeStartedAt).SingleAsync());
            Assert.True(await db.VideoRenditions.AnyAsync(r => r.VideoId == retry.VideoId));
            Assert.True(await db.Reports.AnyAsync(r => r.VideoId == retry.VideoId));
        }

        factory.Storage.BeforeDelete = null;
        response = await superClient.PostAsJsonAsync(Endpoint, new { videoIds = ids, password = elevated });
        response.EnsureSuccessStatusCode();
        var retryResults = await response.Content.ReadFromJsonAsync<PermanentVideoDeletionResult[]>();
        Assert.NotNull(retryResults);
        Assert.Equal([new(first.VideoId, "already_absent"), new(retry.VideoId, "deleted")], retryResults);
        Assert.Equal(sharedPath, Assert.Single(factory.Storage.Objects).Key);
        await using var verify = factory.CreateDb();
        Assert.False(await verify.Videos.AnyAsync(v => ids.Contains(v.VideoId)));
        Assert.True(await verify.Videos.AnyAsync(v => v.VideoId == retained.VideoId));
        Assert.False(await verify.VideoRenditions.AnyAsync(r => ids.Contains(r.VideoId)));
        Assert.False(await verify.Reports.AnyAsync(r => r.VideoId == retry.VideoId));
        Assert.Equal(2, await verify.AuditLogs.CountAsync(a => a.ActorUserId == superId && a.Action == "admin.video.permanent_delete.completed"));

        Video NewVideo(string title, string source, string? thumbnail) => new()
        {
            ChannelId = channel.ChannelId, UploadedByUserId = superId, Title = title, VideoUrl = source, ThumbnailUrl = thumbnail,
            Duration = 120, FileSize = 1024, Status = "published", ModerationStatus = "approved", Visibility = "public", PublishedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task<(HttpClient Client, Guid UserId)> LoginAsync(Guid roleId)
    {
        var email = $"purge_{Guid.NewGuid():N}@example.com";
        var handle = $"purge_{Guid.NewGuid():N}"[..20];
        const string password = "Password123!";
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-HuTube-Client", "web");
        (await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(handle, email, "Purge Test", password))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/v1/auth/verify-email", new TokenRequest(factory.Emails.Token(email)))).EnsureSuccessStatusCode();
        await using var db = factory.CreateDb();
        var user = await db.Users.SingleAsync(u => u.Email == email);
        user.RoleId = roleId;
        await db.SaveChangesAsync();
        client.DefaultRequestHeaders.Add("X-HuTube-App", "admin");
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password, "admin", "Purge test"));
        login.EnsureSuccessStatusCode();
        var tokens = await login.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens!.AccessToken);
        return (client, user.UserId);
    }
}
