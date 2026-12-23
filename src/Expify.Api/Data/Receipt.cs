namespace Expify.Api.Data;

// A receipt the user reviewed and saved, owned by one account. Monthly and per-category views
// (S-03, S-04) query it by UserId and PurchaseDate, then sum Total or the items' Price by Category.
// Column types and lengths are configured in AppDbContext.OnModelCreating.
public class Receipt
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    // Null when the store name is not printed or the user left it blank.
    public string? Store { get; set; }

    public DateOnly PurchaseDate { get; set; }

    // Always PLN for now; stored so a later multi-currency change does not need to guess old rows.
    public string Currency { get; set; } = "PLN";

    public decimal Total { get; set; }

    // Name in the photo store, of the form <userId>/<receiptId>.<ext>.
    public string PhotoName { get; set; } = string.Empty;

    public string PhotoContentType { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public List<ReceiptItem> Items { get; set; } = [];
}
