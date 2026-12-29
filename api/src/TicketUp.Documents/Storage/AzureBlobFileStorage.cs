using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace TicketUp.Documents.Storage;

internal sealed class AzureSettings
{
    public string ConnectionString { get; set; } = "";
    public string Container { get; set; } = "ticketup";
    public bool CreateContainer { get; set; }
}

internal sealed class AzureBlobFileStorage(AzureSettings settings) : IFileStorage
{
    private readonly BlobContainerClient _container = new(settings.ConnectionString, settings.Container);

    public string Name => "Azure";

    public async Task SaveAsync(string key, byte[] content, string contentType, CancellationToken ct)
    {
        Task UploadAsync() => _container.GetBlobClient(key).UploadAsync(
            new BinaryData(content), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } }, ct);
        try { await UploadAsync(); }
        catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.ContainerNotFound && settings.CreateContainer)
        {
            await _container.CreateIfNotExistsAsync(cancellationToken: ct);
            await UploadAsync();
        }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        try { return await _container.GetBlobClient(key).OpenReadAsync(cancellationToken: ct); }
        catch (RequestFailedException ex) when (ex.Status == 404) { return null; }
    }

    public Task DeleteAsync(string key, CancellationToken ct) => _container.GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: ct);
}
