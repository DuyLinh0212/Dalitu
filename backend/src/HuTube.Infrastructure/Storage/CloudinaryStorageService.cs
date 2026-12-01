using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using HuTube.Application.Storage;

namespace HuTube.Infrastructure.Storage;

public sealed class CloudinaryStorageService : IObjectStorage
{
    private readonly Cloudinary _cloudinary;
    private readonly string _cloudName;

    public CloudinaryStorageService(StorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.CloudName)
            || string.IsNullOrWhiteSpace(options.ApiKey)
            || string.IsNullOrWhiteSpace(options.ApiSecret))
            throw new InvalidOperationException("Storage__CloudName, Storage__ApiKey and Storage__ApiSecret are required for Cloudinary.");

        _cloudName = options.CloudName;
        _cloudinary = new Cloudinary(new CloudinaryDotNet.Account(options.CloudName, options.ApiKey, options.ApiSecret))
        {
            Api = { Secure = true }
        };
    }

    public async Task<string> SaveFileAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default)
    {
        var normalizedFolder = "hutube/" + folder.Trim().Trim('/').Replace('\\', '/');
        var parameters = new ImageUploadParams
        {
            File = new FileDescription(fileName, content),
            Folder = normalizedFolder,
            UseFilename = false,
            UniqueFilename = true,
            Overwrite = false
        };

        ImageUploadResult result;
        try
        {
            result = await _cloudinary.UploadAsync(parameters, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ObjectStorageException("Dịch vụ lưu trữ ảnh tạm thời không khả dụng.", ex);
        }
        if (result.Error != null || result.SecureUrl == null)
            throw new ObjectStorageException("Dịch vụ lưu trữ ảnh từ chối yêu cầu tải lên.");

        return result.SecureUrl.AbsoluteUri;
    }

    public async Task<string> SaveVideoAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default)
    {
        var parameters = new VideoUploadParams
        {
            File = new FileDescription(fileName, content),
            Folder = "hutube/" + folder.Trim().Trim('/').Replace('\\', '/'),
            UseFilename = false,
            UniqueFilename = true,
            Overwrite = false
        };
        try
        {
            var result = await _cloudinary.UploadAsync(parameters, ct);
            if (result.Error != null || result.SecureUrl == null)
                throw new ObjectStorageException("Dịch vụ lưu trữ video từ chối yêu cầu tải lên.");
            return result.SecureUrl.AbsoluteUri;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ObjectStorageException) { throw; }
        catch (Exception ex) { throw new ObjectStorageException("Dịch vụ lưu trữ video tạm thời không khả dụng.", ex); }
    }

    public Task<string> GetReadUrlAsync(string storedPath, TimeSpan lifetime, CancellationToken ct = default) => Task.FromResult(storedPath);

    public Task DeleteFileAsync(string relativePath, CancellationToken ct = default) => DeleteAsync(relativePath, false, ct);

    public Task DeleteOwnedFileAsync(string storedPath, CancellationToken ct = default) => DeleteAsync(storedPath, true, ct);

    private async Task DeleteAsync(string storedPath, bool requireOwned, CancellationToken ct)
    {
        if (!Uri.TryCreate(storedPath, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !uri.Host.Equals("res.cloudinary.com", StringComparison.OrdinalIgnoreCase))
        {
            if (requireOwned) throw new ObjectStorageException("Đường dẫn media không thuộc kho lưu trữ đã cấu hình.");
            return;
        }

        var parts = Uri.UnescapeDataString(uri.AbsolutePath).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 7 || parts[0] != _cloudName || parts[1] is not ("image" or "video")
            || parts[2] != "upload" || !parts[3].StartsWith('v') || !long.TryParse(parts[3][1..], out _)
            || parts[4] != "hutube" || parts[5] is not ("video-thumbnails" or "videos" or "video-renditions"))
        {
            if (requireOwned) throw new ObjectStorageException("Đường dẫn media không thuộc thư mục video Cloudinary đã cấu hình.");
            return;
        }

        var publicId = string.Join('/', parts[4..^1].Append(Path.GetFileNameWithoutExtension(parts[^1])));
        try
        {
            ct.ThrowIfCancellationRequested();
            var result = await _cloudinary.DestroyAsync(new DeletionParams(publicId)
            {
                ResourceType = parts[1] == "video" ? ResourceType.Video : ResourceType.Image,
                Invalidate = true
            });
            if (result.Error != null || result.Result is not ("ok" or "not found"))
                throw new ObjectStorageException("Cloudinary từ chối xóa media video.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ObjectStorageException) { throw; }
        catch (Exception ex) { throw new ObjectStorageException("Không thể xóa media video trên Cloudinary.", ex); }
    }
}
