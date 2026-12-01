using HuTube.Application.Storage;

namespace HuTube.Infrastructure.Storage;

/// <summary>
/// Routes images to Cloudinary and videos to R2 while keeping the existing
/// storage abstraction used by the API and application services.
/// </summary>
public sealed class DualObjectStorageService(
    IObjectStorage imageStorage,
    IObjectStorage videoStorage) : IObjectStorage, IDisposable
{
    public Task<string> SaveFileAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default) =>
        imageStorage.SaveFileAsync(folder, fileName, content, contentType, ct);

    public Task<string> SaveVideoAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default) =>
        videoStorage.SaveVideoAsync(folder, fileName, content, contentType, ct);

    public Task<string> GetReadUrlAsync(string storedPath, TimeSpan lifetime, CancellationToken ct = default) =>
        IsVideoStoragePath(storedPath)
            ? videoStorage.GetReadUrlAsync(storedPath, lifetime, ct)
            : imageStorage.GetReadUrlAsync(storedPath, lifetime, ct);

    public Task<bool?> CheckHealthAsync(CancellationToken ct = default) => videoStorage.CheckHealthAsync(ct);

    public Task<Stream> OpenReadAsync(string storedPath, CancellationToken ct = default) =>
        IsVideoStoragePath(storedPath)
            ? videoStorage.OpenReadAsync(storedPath, ct)
            : imageStorage.OpenReadAsync(storedPath, ct);

    public Task DeleteFileAsync(string relativePath, CancellationToken ct = default) =>
        IsVideoStoragePath(relativePath)
            ? videoStorage.DeleteFileAsync(relativePath, ct)
            : imageStorage.DeleteFileAsync(relativePath, ct);

    public Task DeleteOwnedFileAsync(string storedPath, CancellationToken ct = default) =>
        IsVideoStoragePath(storedPath) || storedPath.Contains(".r2.cloudflarestorage.com/", StringComparison.OrdinalIgnoreCase)
            ? videoStorage.DeleteOwnedFileAsync(storedPath, ct)
            : imageStorage.DeleteOwnedFileAsync(storedPath, ct);

    public Task<IReadOnlyList<string>> ListVideoRenditionPathsAsync(Guid videoId, CancellationToken ct = default) =>
        videoStorage.ListVideoRenditionPathsAsync(videoId, ct);

    public void Dispose()
    {
        if (imageStorage is IDisposable imageDisposable) imageDisposable.Dispose();
        if (!ReferenceEquals(imageStorage, videoStorage) && videoStorage is IDisposable videoDisposable) videoDisposable.Dispose();
    }

    private static bool IsR2Path(string path) => path.StartsWith("r2://", StringComparison.OrdinalIgnoreCase);
    private static bool IsVideoStoragePath(string path) => IsR2Path(path)
        || path.StartsWith("local-private://", StringComparison.OrdinalIgnoreCase);
}
