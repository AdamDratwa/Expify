using Microsoft.Extensions.Options;

namespace Expify.Api.Storage;

// Development and test photo store: one file per photo under LocalPath (git-ignored App_Data
// locally, a temp folder in tests). The content type is kept in a sidecar "<name>.contenttype"
// file, so a read returns exactly what SaveAsync was given, as Blob does.
public sealed class LocalFolderReceiptPhotoStore : IReceiptPhotoStore
{
    private const string ContentTypeSuffix = ".contenttype";

    private readonly string root;

    public LocalFolderReceiptPhotoStore(IOptions<PhotoStorageOptions> options, IHostEnvironment environment)
    {
        var localPath = options.Value.LocalPath!;
        // A trailing separator makes the "is under root" check exact (App_Data/photos vs App_Data/photos2).
        root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(localPath, environment.ContentRootPath)) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
    }

    public async Task SaveAsync(string name, Stream content, string contentType, CancellationToken ct)
    {
        var path = Resolve(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // CreateNew: a name is used once, for one new receipt (Blob refuses an overwrite too).
        // An existing file throws here, before anything is written, and is left alone.
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        try
        {
            await using (file)
            {
                await content.CopyToAsync(file, ct);
            }

            await File.WriteAllTextAsync(path + ContentTypeSuffix, contentType, ct);
        }
        catch
        {
            // Like a Blob upload, a save either completes or leaves nothing behind.
            File.Delete(path);
            File.Delete(path + ContentTypeSuffix);
            throw;
        }
    }

    public async Task<(Stream Content, string ContentType)?> OpenReadAsync(string name, CancellationToken ct)
    {
        var path = Resolve(name);
        if (!File.Exists(path))
        {
            return null;
        }

        // A delete can land between the check above and the opens below; treat that as missing.
        try
        {
            var sidecar = path + ContentTypeSuffix;
            var contentType = File.Exists(sidecar)
                ? (await File.ReadAllTextAsync(sidecar, ct)).Trim()
                : "application/octet-stream";

            Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            return (stream, contentType);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public Task DeleteAsync(string name, CancellationToken ct)
    {
        var path = Resolve(name);
        // File.Delete does not throw for a missing file, so this is idempotent.
        File.Delete(path);
        File.Delete(path + ContentTypeSuffix);
        return Task.CompletedTask;
    }

    // Names come from the endpoints (<userId>/<receiptId>.<ext>), but they become file paths here, so
    // refuse anything that could reach outside the folder: rooted names, backslashes, empty or dot
    // segments, and (as a final check) any full path not under root.
    private string Resolve(string name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || Path.IsPathRooted(name)
            || name.Contains('\\')
            || name.Contains(':')
            // That name belongs to another photo's content-type file.
            || name.EndsWith(ContentTypeSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Invalid photo name '{name}'.", nameof(name));
        }

        var segments = name.Split('/');
        if (segments.Any(s => s.Length == 0 || s == "." || s == ".."))
        {
            throw new ArgumentException($"Invalid photo name '{name}'.", nameof(name));
        }

        var fullPath = Path.GetFullPath(Path.Combine([root, .. segments]));
        if (!fullPath.StartsWith(root, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid photo name '{name}'.", nameof(name));
        }

        return fullPath;
    }
}
