namespace Expify.Api.Receipts;

/// <summary>
/// Receipt fields as the review form sees them: the extract response, and the <c>receipt</c> form
/// field of a save, which the client sends back after review. Every field may be null here; the
/// save validator decides what is required. No run metadata (model, provider, tokens) is included.
/// </summary>
/// <param name="PurchaseDate"><c>yyyy-MM-dd</c>, or null.</param>
public sealed record ReceiptFields(
    string? Store,
    string? PurchaseDate,
    string? Currency,
    decimal? Total,
    IReadOnlyList<ReceiptItemFields>? Items);

public sealed record ReceiptItemFields(string? Name, decimal? Price, string? Category);

/// <summary>A saved receipt, as returned by save and by <c>GET /api/receipts/{id}</c>.</summary>
/// <param name="PurchaseDate"><c>yyyy-MM-dd</c>.</param>
/// <param name="Items">In printed order.</param>
public sealed record ReceiptResponse(
    Guid Id,
    string? Store,
    string PurchaseDate,
    string Currency,
    decimal Total,
    IReadOnlyList<ReceiptItemResponse> Items);

public sealed record ReceiptItemResponse(string Name, decimal Price, string Category);
