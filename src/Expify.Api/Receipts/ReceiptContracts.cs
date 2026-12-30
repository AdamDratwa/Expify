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

/// <summary>
/// The caller's spending in one calendar month of purchase date, as returned by
/// <c>GET /api/receipts/monthly-summary?month=yyyy-MM</c>. An empty month has a total of 0, a count
/// of 0 and no categories.
/// </summary>
/// <param name="Month"><c>yyyy-MM</c>, as requested.</param>
/// <param name="Total">Sum of the receipts' totals.</param>
/// <param name="ReceiptCount">Number of receipts in the month.</param>
/// <param name="Categories">
/// Item prices summed per category, largest first, ties in the fixed category order. Categories that
/// sum to exactly 0 are left out; a negative sum (discount lines) stays and sorts last.
/// </param>
public sealed record MonthlySummaryResponse(
    string Month,
    string Currency,
    decimal Total,
    int ReceiptCount,
    IReadOnlyList<CategoryAmount> Categories);

public sealed record CategoryAmount(string Category, decimal Amount);
