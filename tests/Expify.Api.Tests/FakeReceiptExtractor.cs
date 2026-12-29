using Expify.Api.Extraction;

namespace Expify.Api.Tests;

// Stands in for the OpenRouter adapter, so no test calls a real model. One instance serves a whole
// factory; tests in a class run one at a time, so each test that extracts sets the behaviour it
// needs first.
public sealed class FakeReceiptExtractor : IReceiptExtractor
{
    public const string SecretDetail = "secret-detail";

    private volatile Func<ExtractedReceipt> behaviour = () => Sample;

    // Run metadata is filled in so tests can check that none of it reaches the browser.
    public static ExtractedReceipt Sample { get; } = new(
        Store: "Biedronka",
        PurchaseDate: "2026-12-01",
        Currency: "PLN",
        Total: 12.30m,
        Items:
        [
            new ExtractedReceiptItem("Mleko 2%", 4.30m, "groceries"),
            new ExtractedReceiptItem("Mydło", 8.00m, "personal-care"),
        ],
        ModelAlias: "gpt",
        Model: "fake/model",
        ServedBy: "FakeProvider",
        ProviderMs: 1234,
        InputTokens: 100,
        OutputTokens: 50);

    public static ExtractedReceipt AllNull { get; } =
        Sample with { Store = null, PurchaseDate = null, Total = null, Items = [] };

    public void Returns(ExtractedReceipt receipt) => behaviour = () => receipt;

    public void ReturnsAllNull() => Returns(AllNull);

    public void Fails() =>
        behaviour = () => throw new ExtractionFailedException($"OpenRouter returned HTTP 500: {SecretDetail}");

    public async Task<ExtractedReceipt> ExtractAsync(string modelAlias, Stream image, string mediaType, CancellationToken ct)
    {
        // Read the photo like the real adapter does.
        await image.CopyToAsync(Stream.Null, ct);
        return behaviour();
    }
}
