using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace TicketUp.Documents.Storage;

internal sealed class S3Settings
{
    public string? Url { get; set; }
    public string Region { get; set; } = "us-east-1";
    public string Bucket { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";

    /// <summary>Handy on your own computer. Leave it off when someone else manages the bucket.</summary>
    public bool CreateBucket { get; set; }
}

/// <summary>Works with anything that speaks S3: RustFS, AWS S3, Cloudflare R2 and others.</summary>
internal sealed class S3FileStorage : IFileStorage, IDisposable
{
    private readonly S3Settings _settings;
    private readonly AmazonS3Client _client;

    public S3FileStorage(S3Settings settings)
    {
        _settings = settings;
        var config = new AmazonS3Config
        {
            // Not every S3-compatible server knows the newer checksums, so only send them when asked.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };
        if (string.IsNullOrEmpty(settings.Url)) config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(settings.Region);
        else
        {
            config.ServiceURL = settings.Url;
            config.AuthenticationRegion = settings.Region;
            config.ForcePathStyle = true;
        }
        _client = new AmazonS3Client(new BasicAWSCredentials(settings.AccessKey, settings.SecretKey), config);
    }

    public string Name => "S3";

    public async Task SaveAsync(string key, byte[] content, string contentType, CancellationToken ct)
    {
        Task PutAsync() => _client.PutObjectAsync(
            new PutObjectRequest { BucketName = _settings.Bucket, Key = key, ContentType = contentType, InputStream = new MemoryStream(content) }, ct);
        try { await PutAsync(); }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchBucket" && _settings.CreateBucket)
        {
            await _client.PutBucketAsync(_settings.Bucket, ct);
            await PutAsync();
        }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        try { return (await _client.GetObjectAsync(_settings.Bucket, key, ct)).ResponseStream; }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        try { await _client.DeleteObjectAsync(_settings.Bucket, key, ct); }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "NoSuchKey") { }
    }

    public void Dispose() => _client.Dispose();
}
