using Expify.Api.Storage;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Expify.Api.Tests;

// The Development and test photo store on its own, in a throwaway folder.
public sealed class LocalFolderReceiptPhotoStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"expify-store-test-{Guid.NewGuid():N}");
    private readonly LocalFolderReceiptPhotoStore store;

    public LocalFolderReceiptPhotoStoreTests()
    {
        store = new LocalFolderReceiptPhotoStore(
            Options.Create(new PhotoStorageOptions { LocalPath = folder }),
            new TestEnvironment());
    }

    [Fact]
    public async Task A_save_that_fails_midway_leaves_nothing_and_the_name_can_be_used_again()
    {
        await Assert.ThrowsAsync<IOException>(() =>
            store.SaveAsync("user/receipt.jpg", new FailingStream(), "image/jpeg", CancellationToken.None));

        Assert.Null(await store.OpenReadAsync("user/receipt.jpg", CancellationToken.None));
        Assert.Empty(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));

        await store.SaveAsync("user/receipt.jpg", new MemoryStream([1, 2, 3]), "image/jpeg", CancellationToken.None);
        var read = await store.OpenReadAsync("user/receipt.jpg", CancellationToken.None);
        Assert.NotNull(read);
        await using var content = read.Value.Content;
        Assert.Equal("image/jpeg", read.Value.ContentType);
    }

    [Fact]
    public async Task Saving_an_existing_name_throws_and_keeps_the_original()
    {
        await store.SaveAsync("user/receipt.png", new MemoryStream([1, 2, 3]), "image/png", CancellationToken.None);

        await Assert.ThrowsAsync<IOException>(() =>
            store.SaveAsync("user/receipt.png", new MemoryStream([9]), "image/png", CancellationToken.None));

        var read = await store.OpenReadAsync("user/receipt.png", CancellationToken.None);
        Assert.NotNull(read);
        await using var content = read.Value.Content;
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy);
        Assert.Equal([1, 2, 3], copy.ToArray());
    }

    [Theory]
    [InlineData("user/receipt.jpg.contenttype")]
    [InlineData("user/receipt.jpg.ContentType")]
    [InlineData("../outside.jpg")]
    [InlineData("user\\receipt.jpg")]
    public async Task Names_that_are_not_photo_names_are_refused(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => store.OpenReadAsync(name, CancellationToken.None));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Writes a few bytes, then fails the way a dropped upload does.
    private sealed class FailingStream : Stream
    {
        private bool sent;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (sent)
            {
                throw new IOException("The upload was interrupted.");
            }

            sent = true;
            buffer[offset] = 0xFF;
            return 1;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Expify.Api.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
