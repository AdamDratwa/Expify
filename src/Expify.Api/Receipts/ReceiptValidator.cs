using System.Globalization;
using Expify.Api.Extraction;

namespace Expify.Api.Receipts;

/// <summary>A receipt that passed <see cref="ReceiptValidator"/>, trimmed and normalized for storage.</summary>
public sealed record ValidReceipt(
    string? Store,
    DateOnly PurchaseDate,
    string Currency,
    decimal Total,
    IReadOnlyList<ReceiptItemResponse> Items);

/// <summary>
/// Server-side save rules, so a modified client cannot store bad data. Errors are keyed by field
/// (<c>purchaseDate</c>, <c>total</c>, <c>items[2].price</c>, ...) for a ValidationProblem, and every
/// message is safe to show to the user. All money arithmetic is exact decimal arithmetic.
/// </summary>
public static class ReceiptValidator
{
    public const string Currency = "PLN";
    public const int MaxStoreLength = 200;
    public const int MaxItemNameLength = 200;
    public const int MaxItems = 200;
    public const decimal MaxAmount = 1_000_000.00m;

    private static readonly DateOnly EarliestDate = new(2000, 1, 1);

    /// <summary>Parses a <c>yyyy-MM-dd</c> date, or returns null.</summary>
    public static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <param name="todayUtc">Today's date in UTC; the purchase date may be at most one day later.</param>
    /// <returns>The errors, empty when <paramref name="valid"/> is set.</returns>
    public static Dictionary<string, string[]> Validate(ReceiptFields fields, DateOnly todayUtc, out ValidReceipt? valid)
    {
        valid = null;
        var errors = new Dictionary<string, string[]>();

        var store = string.IsNullOrWhiteSpace(fields.Store) ? null : fields.Store.Trim();
        if (store is { Length: > MaxStoreLength })
        {
            errors["store"] = [$"The store name can be at most {MaxStoreLength} characters."];
        }

        var purchaseDate = ParseDate(fields.PurchaseDate);
        if (string.IsNullOrWhiteSpace(fields.PurchaseDate))
        {
            errors["purchaseDate"] = ["Enter the purchase date."];
        }
        else if (purchaseDate is null)
        {
            errors["purchaseDate"] = ["Enter the purchase date as yyyy-MM-dd."];
        }
        else if (purchaseDate > todayUtc.AddDays(1))
        {
            errors["purchaseDate"] = ["The purchase date cannot be in the future."];
        }
        else if (purchaseDate < EarliestDate)
        {
            errors["purchaseDate"] = ["The purchase date cannot be before 2000-01-01."];
        }

        var total = fields.Total;
        if (total is null)
        {
            errors["total"] = ["Enter the total."];
        }
        else if (total <= 0)
        {
            errors["total"] = ["The total must be greater than 0."];
        }
        else if (total > MaxAmount)
        {
            errors["total"] = ["The total can be at most 1,000,000.00."];
        }
        else if (!HasAtMostTwoDecimals(total.Value))
        {
            errors["total"] = ["The total can have at most 2 decimal places."];
        }

        if (!string.Equals(fields.Currency?.Trim(), Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors["currency"] = ["Only receipts in PLN can be saved."];
        }

        var items = new List<ReceiptItemResponse>();
        var itemsValid = true;
        var inputItems = fields.Items ?? [];
        if (inputItems.Count == 0)
        {
            errors["items"] = ["Add at least one item."];
            itemsValid = false;
        }
        else if (inputItems.Count > MaxItems)
        {
            errors["items"] = [$"A receipt can have at most {MaxItems} items."];
            itemsValid = false;
        }
        else
        {
            for (var i = 0; i < inputItems.Count; i++)
            {
                var item = inputItems[i];
                var name = item?.Name?.Trim() ?? string.Empty;
                if (name.Length == 0)
                {
                    errors[$"items[{i}].name"] = ["Enter the item name."];
                    itemsValid = false;
                }
                else if (name.Length > MaxItemNameLength)
                {
                    errors[$"items[{i}].name"] = [$"The item name can be at most {MaxItemNameLength} characters."];
                    itemsValid = false;
                }

                var price = item?.Price;
                if (price is null)
                {
                    errors[$"items[{i}].price"] = ["Enter the item price."];
                    itemsValid = false;
                }
                else if (price == 0)
                {
                    errors[$"items[{i}].price"] = ["The item price cannot be 0."];
                    itemsValid = false;
                }
                else if (Math.Abs(price.Value) > MaxAmount)
                {
                    errors[$"items[{i}].price"] = ["The item price can be at most 1,000,000.00."];
                    itemsValid = false;
                }
                else if (!HasAtMostTwoDecimals(price.Value))
                {
                    errors[$"items[{i}].price"] = ["The item price can have at most 2 decimal places."];
                    itemsValid = false;
                }

                var category = item?.Category;
                if (category is null || !ExtractionPrompt.Categories.Contains(category))
                {
                    errors[$"items[{i}].category"] = ["Choose a category from the list."];
                    itemsValid = false;
                }

                if (itemsValid)
                {
                    items.Add(new ReceiptItemResponse(name, price!.Value, category!));
                }
            }
        }

        // Only meaningful once the total and every price are valid amounts.
        if (itemsValid && !errors.ContainsKey("total"))
        {
            var sum = items.Sum(i => i.Price);
            if (sum != total!.Value)
            {
                errors["items"] =
                [
                    string.Create(CultureInfo.InvariantCulture, $"Item prices add up to {sum:0.00}; the total is {total.Value:0.00}."),
                ];
            }
        }

        if (errors.Count == 0)
        {
            valid = new ValidReceipt(store, purchaseDate!.Value, Currency, total!.Value, items);
        }

        return errors;
    }

    private static bool HasAtMostTwoDecimals(decimal value) => decimal.Round(value, 2) == value;
}
