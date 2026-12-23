namespace Expify.Api.Data;

// One printed line of a receipt. Price may be negative for a printed discount line, so the items
// still add up to the receipt total.
public class ReceiptItem
{
    public int Id { get; set; }

    public Guid ReceiptId { get; set; }

    // 0-based, in printed order.
    public int Position { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Price { get; set; }

    // One of ExtractionPrompt.Categories.
    public string Category { get; set; } = string.Empty;
}
