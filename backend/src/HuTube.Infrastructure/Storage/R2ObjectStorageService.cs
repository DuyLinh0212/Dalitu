using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using HuTube.Application.Storage;

namespace HuTube.Infrastructure.Storage;

public sealed class R2ObjectStorageService : IObjectStorage, IDisposable
{
    private readonly R2Options _options;
    private readonly AmazonS3Client _client;
    private readonly TransferUtility _transfer;
    private const long MultipartThreshold = 100L * 1024 * 1024;
    private const long MultipartPartSize = 64L * 1024 * 1024;

    public R2ObjectStorageService(R2Options options)
    {
        _options = options;
        if (string.IsNullOrWhiteSpace(options.AccountId) || string.IsNullOrWhiteSpace(options.AccessKeyId)
            || string.IsNullOrWhiteSpace(options.SecretAccessKey) || string.IsNullOrWhiteSpace(options.BucketName))
            throw new InvalidOperationException("Storage__R2__AccountId, AccessKeyId, SecretAccessKey và BucketName là bắt buộc.");
        var config = new AmazonS3Config
        {
            ServiceURL = $"https://{options.AccountId}.r2.cloudflarestorage.com",
            AuthenticationRegion = "auto",
            ForcePathStyle = true,
            RetryMode = RequestRetryMode.Adaptive,
            MaxErrorRetry = 5,
            // AWS SDK v4 defaults to request checksums when an S3 operation supports
            // them. R2 does not accept the checksum mode emitted by TransferUtility
            // for multipart completion, so only calculate checksums when required.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED
        };
        _client = new AmazonS3Client(new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey), config);
        _transfer = new TransferUtility(_client, new TransferUtilityConfig
        {
            MinSizeBeforePartUpload = MultipartThreshold,
            // Keep pressure predictable: the CF seeder already uploads one video at a time,
            // and each large object uses at most two concurrent part requests.
            ConcurrentServiceRequests = 2
        });
    }

    public Task<string> SaveFileAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default) =>
        UploadAsync(folder, fileName, content, contentType, ct);

    public Task<string> SaveVideoAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct = default) =>
        UploadAsync(folder, fileName, content, contentType, ct);

    private async Task<string> UploadAsync(string folder, string fileName, Stream content, string contentType, CancellationToken ct)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var key = $"{folder.Trim().Trim('/', '\\').Replace('\\', '/')}/{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid():N}{extension}";
        try
        {
            if (content.CanSeek && content.Length - content.Position >= MultipartThreshold)
            {
                await _transfer.UploadAsync(new TransferUtilityUploadRequest
                {
                    BucketName = _options.BucketName,
                    Key = key,
                    InputStream = content,
                    ContentType = contentType,
                    PartSize = MultipartPartSize,
                    AutoCloseStream = false,
                    AutoResetStreamPosition = false,
                    DisableDefaultChecksumValidation = true,
                    DisablePayloadSigning = true
                }, ct);
            }
            else
            {
                await _client.PutObjectAsync(new PutObjectRequest
                {
                    BucketName = _options.BucketName,
                    Key = key,
                    InputStream = content,
                    ContentType = contentType,
                    AutoCloseStream = false,
                    DisablePayloadSigning = true,
                    DisableDefaultChecksumValidation = true
                }, ct);
            }
            return $"r2://{_options.BucketName}/{key}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new ObjectStorageException("Không thể lưu tệp lên Cloudflare R2.", ex); }
    }

    public Task<string> GetReadUrlAsync(string storedPath, TimeSpan lifetime, CancellationToken ct = default)
    {
        if (!TryObjectKey(storedPath, out var key)) return Task.FromResult(storedPath);
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.BucketName,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime)
        };
        return Task.FromResult(_client.GetPreSignedURL(request));
    }

    public async Task<Stream> OpenReadAsync(string storedPath, CancellationToken ct = default)
    {
        if (!TryObjectKey(storedPath, out var key)) throw new FileNotFoundException("Không tìm thấy bằng chứng.");
        var response = await _client.GetObjectAsync(_options.BucketName, key, ct);
        return response.ResponseStream;
    }

    public async Task<bool?> CheckHealthAsync(CancellationToken ct = default)
    {
        await _client.ListObjectsV2Async(new ListObjectsV2Request
        {
            BucketName = _options.BucketName,
            MaxKeys = 1
        }, ct);
        return true;
    }

    public async Task<IReadOnlyList<string>> ListVideoRenditionPathsAsync(Guid videoId, CancellationToken ct = default)
    {
        var paths = new List<string>();
        var request = new ListObjectsV2Request
        {
            BucketName = _options.BucketName,
            Prefix = $"video-renditions/{videoId:N}/"
        };

        try
        {
            await foreach (var response in _client.Paginators.ListObjectsV2(request).Responses.WithCancellation(ct))
            {
                foreach (var item in response.S3Objects ?? [])
                    paths.Add($"r2://{_options.BucketName}/{item.Key}");
            }
            return paths;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new ObjectStorageException("Không thể liệt kê các bản chất lượng trên Cloudflare R2.", ex); }
    }

    public async Task DeleteFileAsync(string relativePath, CancellationToken ct = default)
    {
        if (!TryObjectKey(relativePath, out var key)) return;
        await DeleteObjectAsync(key, ct);
    }

    public Task DeleteOwnedFileAsync(string storedPath, CancellationToken ct = default)
    {
        if (TryObjectKey(storedPath, out var key)) return DeleteObjectAsync(key, ct);
        var bucketPrefix = $"/{_options.BucketName}/";
        if (Uri.TryCreate(storedPath, UriKind.Absolute, out var uri) && uri.Scheme == "https"
            && uri.Host.Equals($"{_options.AccountId}.r2.cloudflarestorage.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith(bucketPrefix, StringComparison.Ordinal) && uri.AbsolutePath.Length > bucketPrefix.Length)
            return DeleteObjectAsync(Uri.UnescapeDataString(uri.AbsolutePath[bucketPrefix.Length..]), ct);
        throw new ObjectStorageException("Đường dẫn không thuộc bucket Cloudflare R2 đã cấu hình.");
    }

    private async Task DeleteObjectAsync(string key, CancellationToken ct)
    {
        try { await _client.DeleteObjectAsync(_options.BucketName, key, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new ObjectStorageException("Không thể xóa tệp trên Cloudflare R2.", ex); }
    }

    private bool TryObjectKey(string value, out string key)
    {
        var prefix = $"r2://{_options.BucketName}/";
        key = value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value[prefix.Length..] : "";
        return key.Length > 0;
    }

    public void Dispose()
    {
        _transfer.Dispose();
        _client.Dispose();
    }
}
