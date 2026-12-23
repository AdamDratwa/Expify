namespace Expify.Api.Storage;

/// <summary>
/// Stores receipt photos by name, so endpoints never know whether they live in Azure Blob
/// (production) or a local folder (Development and tests). Names have the form
/// <c>&lt;userId&gt;/&lt;receiptId&gt;.&lt;ext&gt;</c>; callers check ownership before they ask for one.
/// </summary>
public interface IReceiptPhotoStore
{
    /// <summary>Writes a new photo. Fails if a photo with this name already exists.</summary>
    Task SaveAsync(string name, Stream content, string contentType, CancellationToken ct);

    /// <summary>Opens a photo for reading, or returns null when no photo has this name. The caller disposes the stream.</summary>
    Task<(Stream Content, string ContentType)?> OpenReadAsync(string name, CancellationToken ct);

    /// <summary>Deletes a photo. Deleting a missing name is not an error.</summary>
    Task DeleteAsync(string name, CancellationToken ct);
}
