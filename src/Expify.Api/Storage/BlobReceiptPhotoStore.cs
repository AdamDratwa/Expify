using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;

namespace Expify.Api.Storage;

// Production photo store: a private Blob container reached with DefaultAzureCredential, which on
// App Service is the app's system-assigned managed identity (Storage Blob Data Contributor), so no
// key or connection string exists. Registered as a singleton: the client is thread-safe and caches
// its token.
public sealed class BlobReceiptPhotoStore : IReceiptPhotoStore
{
    private readonly BlobContainerClient container;

    public BlobReceiptPhotoStore(IOptions<PhotoStorageOptions> options)
    {
        var settings = options.Value;
        var service = new BlobServiceClient(new Uri(settings.BlobServiceUri!), new DefaultAzureCredential());
        // The container is created by the owner with the storage account; creating it here would need
        // a broader role than the app has.
        container = service.GetBlobContainerClient(settings.Container);
    }

    public async Task SaveAsync(string name, Stream content, string contentType, CancellationToken ct)
    {
        // Without an explicit content type Blob serves application/octet-stream.
        await container.GetBlobClient(name).UploadAsync(
            content,
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
                // Never overwrite: a name is used once, for one new receipt.
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
            },
            ct);
    }

    public async Task<(Stream Content, string ContentType)?> OpenReadAsync(string name, CancellationToken ct)
    {
        try
        {
            var response = await container.GetBlobClient(name).DownloadStreamingAsync(cancellationToken: ct);
            return (response.Value.Content, response.Value.Details.ContentType);
        }
        catch (RequestFailedException ex) when (ex.Status == StatusCodes.Status404NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string name, CancellationToken ct) =>
        await container.GetBlobClient(name).DeleteIfExistsAsync(cancellationToken: ct);
}
