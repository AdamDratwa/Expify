using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Expify.Api.Extraction;
using Expify.Api.Receipts;
using Expify.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Expify.Api.Tests;

public class ReceiptApiTests(ExpifyApiFactory factory) : IClassFixture<ExpifyApiFactory>
{
    private const string Password = "correct horse battery";

    // Any bytes do: nothing on the server decodes the image.
    private static readonly byte[] PhotoBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5];

    [Theory]
    [InlineData("POST", "/api/receipts/extract")]
    [InlineData("POST", "/api/receipts")]
    [InlineData("GET", "/api/receipts/7d1f6a52-5b0e-4a51-9d0c-1f8a3c3b2a10")]
    [InlineData("GET", "/api/receipts/7d1f6a52-5b0e-4a51-9d0c-1f8a3c3b2a10/photo")]
    [InlineData("GET", "/api/receipts/categories")]
    public async Task Signed_out_calls_return_401(string method, string path)
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            request.Content = PhotoForm(PhotoBytes, "image/png");
        }

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Extract_returns_the_receipt_fields_without_run_metadata()
    {
        factory.Extractor.Returns(FakeReceiptExtractor.Sample);
        using var client = await SignedInClientAsync();

        var response = await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            ["currency", "items", "purchaseDate", "store", "total"],
            body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Biedronka", body.GetProperty("store").GetString());
        Assert.Equal("2026-12-01", body.GetProperty("purchaseDate").GetString());
        Assert.Equal("PLN", body.GetProperty("currency").GetString());
        Assert.Equal(12.30m, body.GetProperty("total").GetDecimal());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(
            ["category", "name", "price"],
            items[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Mleko 2%", items[0].GetProperty("name").GetString());
        Assert.Equal(4.30m, items[0].GetProperty("price").GetDecimal());
        Assert.Equal("groceries", items[0].GetProperty("category").GetString());
    }

    [Fact]
    public async Task Extract_returns_null_for_a_date_that_is_not_yyyy_MM_dd()
    {
        factory.Extractor.Returns(FakeReceiptExtractor.Sample with { PurchaseDate = "01.12.2026" });
        using var client = await SignedInClientAsync();

        var response = await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, body.GetProperty("purchaseDate").ValueKind);
    }

    [Fact]
    public async Task Extract_failure_returns_502_without_internal_detail()
    {
        factory.Extractor.Fails();
        using var client = await SignedInClientAsync();

        var response = await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(FakeReceiptExtractor.SecretDetail, text);
        Assert.Equal(ReceiptEndpoints.CouldNotReadMessage, await ReadDetailAsync(response));
    }

    [Fact]
    public async Task Extract_with_nothing_read_returns_422()
    {
        factory.Extractor.ReturnsAllNull();
        using var client = await SignedInClientAsync();

        var response = await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ReceiptEndpoints.CouldNotReadMessage, await ReadDetailAsync(response));
    }

    [Fact]
    public async Task Extract_without_a_photo_returns_400()
    {
        factory.Extractor.Returns(FakeReceiptExtractor.Sample);
        using var client = await SignedInClientAsync();

        var noBody = await client.PostAsync("/api/receipts/extract", content: null);
        var noPhoto = await client.PostAsync("/api/receipts/extract", new MultipartFormDataContent
        {
            { new StringContent("x"), "other" },
        });
        var emptyPhoto = await client.PostAsync("/api/receipts/extract", PhotoForm([], "image/jpeg"));

        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noPhoto.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, emptyPhoto.StatusCode);
    }

    [Fact]
    public async Task Extract_with_an_unsupported_type_returns_400()
    {
        factory.Extractor.Returns(FakeReceiptExtractor.Sample);
        using var client = await SignedInClientAsync();

        var response = await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/gif"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Extract_with_a_photo_over_10_MB_returns_413()
    {
        factory.Extractor.Returns(FakeReceiptExtractor.Sample);
        using var client = await SignedInClientAsync();

        var response = await client.PostAsync(
            "/api/receipts/extract",
            PhotoForm(new byte[ReceiptEndpoints.MaxPhotoBytes + 1], "image/jpeg"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(ReceiptEndpoints.PhotoTooLargeMessage, await ReadDetailAsync(response));
    }

    [Fact]
    public async Task Extract_is_rate_limited_per_account()
    {
        factory.Extractor.Returns(FakeReceiptExtractor.Sample);
        await using var limitedFactory = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Receipts:ExtractPerMinute", "2"));
        using var client = await SignedInClientAsync(limitedFactory);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"))).StatusCode);
        var limited = await client.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"));

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(ReceiptEndpoints.TooManyExtractsMessage, await ReadDetailAsync(limited));

        // The limit is per account, and only on extract.
        using var other = await SignedInClientAsync(limitedFactory);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync("/api/receipts/extract", PhotoForm(PhotoBytes, "image/jpeg"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/receipts/categories")).StatusCode);
    }

    [Fact]
    public async Task Saved_receipt_reads_back_with_its_photo()
    {
        using var client = await SignedInClientAsync();
        var receipt = new
        {
            store = "  Biedronka  ",
            purchaseDate = "2026-12-01",
            currency = "pln",
            total = 12.3m,
            items = new[]
            {
                new { name = " Mleko 2% ", price = 4.30m, category = "groceries" },
                new { name = "Mydło", price = 8m, category = "personal-care" },
            },
        };

        var save = await SaveAsync(client, receipt, PhotoBytes, "image/png");

        Assert.Equal(HttpStatusCode.Created, save.StatusCode);
        var saved = await save.Content.ReadFromJsonAsync<JsonElement>();
        var id = saved.GetProperty("id").GetGuid();
        Assert.Equal($"/api/receipts/{id}", save.Headers.Location?.OriginalString);

        var get = await client.GetAsync($"/api/receipts/{id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal("Biedronka", body.GetProperty("store").GetString());
        Assert.Equal("2026-12-01", body.GetProperty("purchaseDate").GetString());
        Assert.Equal("PLN", body.GetProperty("currency").GetString());
        Assert.Equal(12.30m, body.GetProperty("total").GetDecimal());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal("Mleko 2%", items[0].GetProperty("name").GetString());
        Assert.Equal(4.30m, items[0].GetProperty("price").GetDecimal());
        Assert.Equal("groceries", items[0].GetProperty("category").GetString());
        Assert.Equal("Mydło", items[1].GetProperty("name").GetString());
        Assert.Equal(8.00m, items[1].GetProperty("price").GetDecimal());
        Assert.Equal("personal-care", items[1].GetProperty("category").GetString());

        var photo = await client.GetAsync($"/api/receipts/{id}/photo");
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        Assert.Equal("image/png", photo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(PhotoBytes, await photo.Content.ReadAsByteArrayAsync());
        Assert.Equal(["nosniff"], photo.Headers.GetValues("X-Content-Type-Options"));
        Assert.True(photo.Headers.CacheControl?.Private);
        Assert.Equal(TimeSpan.FromHours(1), photo.Headers.CacheControl?.MaxAge);
    }

    [Fact]
    public async Task Another_account_gets_404_for_the_receipt_and_its_photo()
    {
        using var owner = await SignedInClientAsync();
        var save = await SaveAsync(owner, ValidReceipt(), PhotoBytes, "image/jpeg");
        Assert.Equal(HttpStatusCode.Created, save.StatusCode);
        var id = (await save.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var other = await SignedInClientAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/receipts/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/receipts/{id}/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/receipts/{id}")).StatusCode);
    }

    [Fact]
    public async Task Save_returns_503_with_a_plain_message_when_the_photo_cannot_be_stored()
    {
        await using var failingStorage = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IReceiptPhotoStore, UnavailablePhotoStore>()));
        using var client = await SignedInClientAsync(failingStorage);

        var response = await SaveAsync(client, ValidReceipt(), PhotoBytes, "image/jpeg");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(ReceiptEndpoints.PhotoNotStoredMessage, await ReadDetailAsync(response));
        Assert.DoesNotContain(UnavailablePhotoStore.SecretDetail, body);
    }

    [Theory]
    [InlineData("not a uri")]
    [InlineData("http://account.blob.core.windows.net")]
    public void A_blob_service_uri_that_is_not_absolute_https_stops_startup(string uri)
    {
        using var misconfigured = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Storage:Photos:BlobServiceUri", uri));

        var ex = Assert.ThrowsAny<Exception>(() => misconfigured.CreateClient());

        Assert.Contains("Storage__Photos__BlobServiceUri", ex.ToString());
    }

    [Fact]
    public async Task Missing_receipt_returns_404()
    {
        using var client = await SignedInClientAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/receipts/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/receipts/{Guid.NewGuid()}/photo")).StatusCode);
    }

    [Fact]
    public async Task Item_prices_that_do_not_add_up_to_the_total_return_400_on_items()
    {
        using var client = await SignedInClientAsync();

        var response = await SaveAsync(client, ValidReceipt(total: 12.31m), PhotoBytes, "image/jpeg");

        var errors = await ReadErrorsAsync(response);
        Assert.Equal(["Item prices add up to 12.30; the total is 12.31."], errors["items"]);
    }

    [Fact]
    public async Task A_negative_discount_line_that_balances_saves()
    {
        using var client = await SignedInClientAsync();
        var receipt = new
        {
            store = (string?)null,
            purchaseDate = "2026-12-01",
            currency = "PLN",
            total = 9.50m,
            items = new[]
            {
                new { name = "Kawa", price = 12.00m, category = "groceries" },
                new { name = "Rabat", price = -2.50m, category = "groceries" },
            },
        };

        var response = await SaveAsync(client, receipt, PhotoBytes, "image/webp");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, body.GetProperty("store").ValueKind);
        Assert.Equal(-2.50m, body.GetProperty("items")[1].GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task A_currency_other_than_PLN_returns_400()
    {
        using var client = await SignedInClientAsync();

        var response = await SaveAsync(client, ValidReceipt(currency: "EUR"), PhotoBytes, "image/jpeg");

        Assert.True((await ReadErrorsAsync(response)).ContainsKey("currency"));
    }

    [Fact]
    public async Task An_unknown_category_returns_400()
    {
        using var client = await SignedInClientAsync();

        var response = await SaveAsync(client, ValidReceipt(secondCategory: "snacks"), PhotoBytes, "image/jpeg");

        Assert.True((await ReadErrorsAsync(response)).ContainsKey("items[1].category"));
    }

    [Fact]
    public async Task A_missing_date_returns_400()
    {
        using var client = await SignedInClientAsync();

        var response = await SaveAsync(client, ValidReceipt(purchaseDate: null), PhotoBytes, "image/jpeg");

        Assert.True((await ReadErrorsAsync(response)).ContainsKey("purchaseDate"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-12.30")]
    public async Task A_total_that_is_not_positive_returns_400(string total)
    {
        using var client = await SignedInClientAsync();

        var response = await SaveAsync(client, ValidReceipt(total: decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture)), PhotoBytes, "image/jpeg");

        Assert.True((await ReadErrorsAsync(response)).ContainsKey("total"));
    }

    [Fact]
    public async Task Zero_items_returns_400()
    {
        using var client = await SignedInClientAsync();
        var receipt = new
        {
            store = "Biedronka",
            purchaseDate = "2026-12-01",
            currency = "PLN",
            total = 12.30m,
            items = Array.Empty<object>(),
        };

        var response = await SaveAsync(client, receipt, PhotoBytes, "image/jpeg");

        Assert.True((await ReadErrorsAsync(response)).ContainsKey("items"));
    }

    [Fact]
    public async Task A_receipt_field_that_is_not_json_returns_400()
    {
        using var client = await SignedInClientAsync();
        var form = PhotoForm(PhotoBytes, "image/jpeg");
        form.Add(new StringContent("{ not json"), "receipt");

        var response = await client.PostAsync("/api/receipts", form);

        Assert.True((await ReadErrorsAsync(response)).ContainsKey("receipt"));
    }

    [Fact]
    public async Task Categories_returns_the_10_values_in_order()
    {
        using var client = await SignedInClientAsync();

        var response = await client.GetAsync("/api/receipts/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var categories = (await response.Content.ReadFromJsonAsync<string[]>())!;
        Assert.Equal(
            ["groceries", "dining", "household", "personal-care", "health", "clothing", "electronics", "transport", "entertainment", "other"],
            categories);
        Assert.Equal(ExtractionPrompt.Categories, categories);
    }

    // Items add up to 12.30 unless the total is overridden.
    private static object ValidReceipt(
        decimal total = 12.30m,
        string? currency = "PLN",
        string? purchaseDate = "2026-12-01",
        string secondCategory = "personal-care") => new
        {
            store = "Biedronka",
            purchaseDate,
            currency,
            total,
            items = new[]
            {
                new { name = "Mleko 2%", price = 4.30m, category = "groceries" },
                new { name = "Mydło", price = 8.00m, category = secondCategory },
            },
        };

    private static MultipartFormDataContent PhotoForm(byte[] bytes, string contentType)
    {
        var photo = new ByteArrayContent(bytes);
        photo.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new MultipartFormDataContent { { photo, "photo", "receipt" } };
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, object receipt, byte[] photo, string contentType)
    {
        var form = PhotoForm(photo, contentType);
        form.Add(new StringContent(JsonSerializer.Serialize(receipt)), "receipt");
        return client.PostAsync("/api/receipts", form);
    }

    private Task<HttpClient> SignedInClientAsync() => SignedInClientAsync(factory);

    private static async Task<HttpClient> SignedInClientAsync(WebApplicationFactory<Program> host)
    {
        var client = ExpifyApiFactory.CreateApiClient(host);
        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new { email = $"user-{Guid.NewGuid():N}@example.test", password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return client;
    }

    // Fails every write the way Blob does when the role or container is missing.
    private sealed class UnavailablePhotoStore : IReceiptPhotoStore
    {
        public const string SecretDetail = "AuthorizationPermissionMismatch secret-detail";

        public Task SaveAsync(string name, Stream content, string contentType, CancellationToken ct) =>
            throw new Azure.RequestFailedException(403, SecretDetail);

        public Task<(Stream Content, string ContentType)?> OpenReadAsync(string name, CancellationToken ct) =>
            Task.FromResult<(Stream Content, string ContentType)?>(null);

        public Task DeleteAsync(string name, CancellationToken ct) => Task.CompletedTask;
    }

    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString();

    private static async Task<Dictionary<string, string[]>> ReadErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
    }
}
