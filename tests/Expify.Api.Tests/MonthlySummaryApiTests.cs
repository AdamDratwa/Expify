using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Expify.Api.Receipts;
using static Expify.Api.Tests.ReceiptTestHelpers;

namespace Expify.Api.Tests;

// Each test signs in as a fresh account, so receipts saved by other tests in the shared database
// never reach its sums.
public class MonthlySummaryApiTests(ExpifyApiFactory factory) : IClassFixture<ExpifyApiFactory>
{
    [Fact]
    public async Task Sums_items_per_category_and_receipt_totals_over_several_receipts()
    {
        using var client = await SignedInClientAsync(factory);
        await SaveReceiptAsync(client, "2026-11-03", (10.00m, "groceries"), (5.50m, "household"));
        await SaveReceiptAsync(client, "2026-11-15", (7.25m, "groceries"), (20.00m, "dining"));
        await SaveReceiptAsync(client, "2026-11-28", (3.00m, "health"));

        var summary = await GetSummaryAsync(client, "2026-11");

        Assert.Equal("2026-11", summary.GetProperty("month").GetString());
        Assert.Equal("PLN", summary.GetProperty("currency").GetString());
        Assert.Equal(45.75m, summary.GetProperty("total").GetDecimal());
        Assert.Equal(3, summary.GetProperty("receiptCount").GetInt32());
        Assert.Equal(
            [("dining", 20.00m), ("groceries", 17.25m), ("household", 5.50m), ("health", 3.00m)],
            Categories(summary));
    }

    [Fact]
    public async Task A_discount_line_lowers_its_category_and_a_negative_sum_sorts_last()
    {
        using var client = await SignedInClientAsync(factory);
        await SaveReceiptAsync(client, "2026-11-05", (40.00m, "groceries"), (-3.00m, "other"));
        await SaveReceiptAsync(client, "2026-11-06", (12.00m, "dining"));

        var summary = await GetSummaryAsync(client, "2026-11");

        Assert.Equal(49.00m, summary.GetProperty("total").GetDecimal());
        Assert.Equal(2, summary.GetProperty("receiptCount").GetInt32());
        Assert.Equal(
            [("groceries", 40.00m), ("dining", 12.00m), ("other", -3.00m)],
            Categories(summary));
    }

    [Fact]
    public async Task Categories_with_the_same_sum_follow_the_fixed_category_order()
    {
        using var client = await SignedInClientAsync(factory);
        // Saved in the opposite order to the fixed list (groceries, dining, household, ...).
        await SaveReceiptAsync(client, "2026-11-10", (5.00m, "household"), (5.00m, "dining"), (5.00m, "groceries"));

        var summary = await GetSummaryAsync(client, "2026-11");

        Assert.Equal(
            [("groceries", 5.00m), ("dining", 5.00m), ("household", 5.00m)],
            Categories(summary));
    }

    [Fact]
    public async Task A_category_whose_items_cancel_to_zero_is_not_listed()
    {
        using var client = await SignedInClientAsync(factory);
        await SaveReceiptAsync(client, "2026-11-10", (10.00m, "groceries"), (4.00m, "other"));
        await SaveReceiptAsync(client, "2026-11-11", (6.00m, "groceries"), (-4.00m, "other"));

        var summary = await GetSummaryAsync(client, "2026-11");

        Assert.Equal(16.00m, summary.GetProperty("total").GetDecimal());
        Assert.Equal([("groceries", 16.00m)], Categories(summary));
    }

    [Fact]
    public async Task Only_receipts_dated_within_the_calendar_month_are_counted()
    {
        using var client = await SignedInClientAsync(factory);
        await SaveReceiptAsync(client, "2026-10-31", (1.00m, "groceries"));
        await SaveReceiptAsync(client, "2026-11-01", (2.00m, "groceries"));
        await SaveReceiptAsync(client, "2026-11-30", (4.00m, "groceries"));
        await SaveReceiptAsync(client, "2026-12-01", (8.00m, "groceries"));

        var november = await GetSummaryAsync(client, "2026-11");

        Assert.Equal(6.00m, november.GetProperty("total").GetDecimal());
        Assert.Equal(2, november.GetProperty("receiptCount").GetInt32());
        Assert.Equal([("groceries", 6.00m)], Categories(november));
        Assert.Equal(1.00m, (await GetSummaryAsync(client, "2026-10")).GetProperty("total").GetDecimal());
        Assert.Equal(8.00m, (await GetSummaryAsync(client, "2026-12")).GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Another_accounts_receipts_are_not_counted()
    {
        using var owner = await SignedInClientAsync(factory);
        using var other = await SignedInClientAsync(factory);
        await SaveReceiptAsync(owner, "2026-11-10", (10.00m, "groceries"));
        await SaveReceiptAsync(other, "2026-11-10", (99.00m, "dining"));

        var summary = await GetSummaryAsync(owner, "2026-11");

        Assert.Equal(10.00m, summary.GetProperty("total").GetDecimal());
        Assert.Equal(1, summary.GetProperty("receiptCount").GetInt32());
        Assert.Equal([("groceries", 10.00m)], Categories(summary));
    }

    [Fact]
    public async Task An_empty_month_returns_zeros_and_no_categories()
    {
        using var client = await SignedInClientAsync(factory);

        var summary = await GetSummaryAsync(client, "2026-11");

        Assert.Equal(
            ["categories", "currency", "month", "receiptCount", "total"],
            summary.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("2026-11", summary.GetProperty("month").GetString());
        Assert.Equal("PLN", summary.GetProperty("currency").GetString());
        Assert.Equal(0m, summary.GetProperty("total").GetDecimal());
        Assert.Equal(0, summary.GetProperty("receiptCount").GetInt32());
        Assert.Equal(0, summary.GetProperty("categories").GetArrayLength());
    }

    [Theory]
    [InlineData("/api/receipts/monthly-summary")]
    [InlineData("/api/receipts/monthly-summary?month=")]
    [InlineData("/api/receipts/monthly-summary?month=2026-13")]
    [InlineData("/api/receipts/monthly-summary?month=2026-00")]
    [InlineData("/api/receipts/monthly-summary?month=2026-1")]
    [InlineData("/api/receipts/monthly-summary?month=abc")]
    [InlineData("/api/receipts/monthly-summary?month=1999-12")]
    [InlineData("/api/receipts/monthly-summary?month=2100-01")]
    [InlineData("/api/receipts/monthly-summary?month=2026-11-01")]
    public async Task A_month_that_is_not_yyyy_MM_returns_400_on_month(string path)
    {
        using var client = await SignedInClientAsync(factory);

        var response = await client.GetAsync(path);

        var errors = await ReadErrorsAsync(response);
        Assert.Equal([ReceiptEndpoints.InvalidMonthMessage], errors["month"]);
    }

    // Saves a valid receipt whose total is the sum of the given item prices.
    private static async Task SaveReceiptAsync(HttpClient client, string purchaseDate, params (decimal Price, string Category)[] items)
    {
        var receipt = new
        {
            store = "Biedronka",
            purchaseDate,
            currency = "PLN",
            total = items.Sum(i => i.Price),
            items = items.Select((item, i) => new { name = $"Item {i + 1}", price = item.Price, category = item.Category }).ToArray(),
        };

        var response = await SaveAsync(client, receipt, PhotoBytes, "image/jpeg");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<JsonElement> GetSummaryAsync(HttpClient client, string month)
    {
        var response = await client.GetAsync($"/api/receipts/monthly-summary?month={month}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<(string Category, decimal Amount)> Categories(JsonElement summary) =>
        summary.GetProperty("categories").EnumerateArray()
            .Select(c => (c.GetProperty("category").GetString()!, c.GetProperty("amount").GetDecimal()))
            .ToList();
}
