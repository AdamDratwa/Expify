namespace Expify.Api.Storage;

/// <summary>
/// Photo storage settings bound from <c>Storage:Photos</c>. Production sets
/// <c>BlobServiceUri</c> (App Service setting <c>Storage__Photos__BlobServiceUri</c>) and reaches it
/// through the managed identity; Development sets <c>LocalPath</c>. Program.cs refuses to start when
/// neither is set.
/// </summary>
public sealed class PhotoStorageOptions
{
    public const string SectionName = "Storage:Photos";

    /// <summary>Blob service endpoint, for example <c>https://&lt;account&gt;.blob.core.windows.net</c>.</summary>
    public string? BlobServiceUri { get; set; }

    /// <summary>Private container that holds the photos. The owner creates it; the app never does.</summary>
    public string Container { get; set; } = "receipts";

    /// <summary>Folder for photos when no Blob endpoint is set, relative to the content root unless rooted.</summary>
    public string? LocalPath { get; set; }
}
