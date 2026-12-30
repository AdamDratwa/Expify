using System.Net;
using System.Text;
using System.Text.Json;
using Expify.Api.Extraction;
using Microsoft.Extensions.Options;

namespace Expify.Api.Tests;

// The real OpenRouter adapter against a stub HTTP handler: no network, no model. These lock down the
// hand-written streamed request body (base64 chunks, precomputed length, closing bytes) and the
// reply parsing, which the endpoint tests replace with FakeReceiptExtractor.
public sealed class OpenRouterReceiptExtractorTests
{
    private const string ApiKey = "test-key-do-not-log";
    private const string Slug = "openai/test-model";

    // Chunks are 48 KB (49152 bytes): cover empty, every base64 remainder, and both sides of a chunk edge.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(49151)]
    [InlineData(49152)]
    [InlineData(49153)]
    [InlineData(150_001)]
    public async Task Request_body_is_valid_json_with_the_whole_photo_and_an_exact_length(int size)
    {
        var photo = new byte[size];
        new Random(size).NextBytes(photo);
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, SuccessEnvelope(ValidFields)));

        await CreateExtractor(handler).ExtractAsync("gpt", new MemoryStream(photo), "image/jpeg", CancellationToken.None);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal(sent.Body.Length, sent.ContentLength);
        Assert.Equal("Bearer " + ApiKey, sent.Authorization);

        using var json = JsonDocument.Parse(sent.Body);
        var root = json.RootElement;
        Assert.Equal(Slug, root.GetProperty("model").GetString());
        Assert.Equal("json_schema", root.GetProperty("response_format").GetProperty("type").GetString());
        var url = root.GetProperty("messages")[1].GetProperty("content")[0].GetProperty("image_url").GetProperty("url").GetString();
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(photo), url);
    }

    [Fact]
    public async Task A_valid_reply_maps_fields_and_run_metadata()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, SuccessEnvelope(ValidFields)));

        var receipt = await CreateExtractor(handler).ExtractAsync("GPT", new MemoryStream([1, 2, 3]), "image/png", CancellationToken.None);

        Assert.Equal("Biedronka", receipt.Store);
        Assert.Equal("2026-12-01", receipt.PurchaseDate);
        Assert.Equal("PLN", receipt.Currency);
        Assert.Equal(12.30m, receipt.Total);
        Assert.Collection(
            receipt.Items,
            item => Assert.Equal(new ExtractedReceiptItem("Mleko", 4.30m, "groceries"), item),
            item => Assert.Equal(new ExtractedReceiptItem("Rabat", -1.00m, "groceries"), item),
            item => Assert.Equal(new ExtractedReceiptItem("Mydło", 9.00m, "personal-care"), item));
        Assert.Equal("GPT", receipt.ModelAlias);
        Assert.Equal(Slug, receipt.Model);
        Assert.Equal("OpenAI", receipt.ServedBy);
        Assert.Equal(1446, receipt.InputTokens);
        Assert.Equal(662, receipt.OutputTokens);
    }

    [Fact]
    public async Task A_reply_wrapped_in_a_code_fence_is_accepted()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, SuccessEnvelope("```json\n" + ValidFields + "\n```")));

        var receipt = await CreateExtractor(handler).ExtractAsync("gpt", new MemoryStream([1]), "image/jpeg", CancellationToken.None);

        Assert.Equal(12.30m, receipt.Total);
    }

    public static TheoryData<string, HttpStatusCode, string> FailingReplies => new()
    {
        { "HTTP error", HttpStatusCode.InternalServerError, """{"error":{"message":"upstream exploded","code":500}}""" },
        { "HTML gateway page", HttpStatusCode.BadGateway, "<html>Bad gateway</html>" },
        { "200 with error", HttpStatusCode.OK, """{"error":{"message":"quota","code":429}}""" },
        { "no choices", HttpStatusCode.OK, """{"choices":[]}""" },
        { "truncated", HttpStatusCode.OK, Envelope("length", ValidFields) },
        { "envelope not json", HttpStatusCode.OK, "not json" },
        { "content not json", HttpStatusCode.OK, SuccessEnvelope("I cannot read this receipt.") },
        { "unknown category", HttpStatusCode.OK, SuccessEnvelope(ValidFields.Replace("personal-care", "toys")) },
        { "missing items", HttpStatusCode.OK, SuccessEnvelope("""{"store":null,"purchaseDate":null,"currency":"PLN","total":null}""") },
        { "empty content", HttpStatusCode.OK, SuccessEnvelope("") },
    };

    [Theory]
    [MemberData(nameof(FailingReplies))]
    public async Task A_bad_reply_throws_ExtractionFailedException_without_the_key(string caseName, HttpStatusCode status, string body)
    {
        var handler = new StubHandler(_ => Reply(status, body));

        var ex = await Assert.ThrowsAsync<ExtractionFailedException>(() =>
            CreateExtractor(handler).ExtractAsync("gpt", new MemoryStream([1, 2, 3]), "image/jpeg", CancellationToken.None));

        Assert.False(ex.Message.Contains(ApiKey, StringComparison.Ordinal), $"{caseName}: the key leaked into the message");
    }

    [Fact]
    public async Task A_transport_failure_throws_ExtractionFailedException()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("connection refused"));

        await Assert.ThrowsAsync<ExtractionFailedException>(() =>
            CreateExtractor(handler).ExtractAsync("gpt", new MemoryStream([1]), "image/jpeg", CancellationToken.None));
    }

    [Fact]
    public async Task An_unknown_alias_or_missing_key_fails_before_any_call()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, SuccessEnvelope(ValidFields)));

        await Assert.ThrowsAsync<ExtractionFailedException>(() =>
            CreateExtractor(handler).ExtractAsync("unknown", new MemoryStream([1]), "image/jpeg", CancellationToken.None));
        await Assert.ThrowsAsync<ExtractionFailedException>(() =>
            CreateExtractor(handler, apiKey: "").ExtractAsync("gpt", new MemoryStream([1]), "image/jpeg", CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    // Sums to the total, includes a printed discount line.
    private const string ValidFields = """
        {"store":"Biedronka","purchaseDate":"2026-12-01","currency":"PLN","total":12.30,
         "items":[{"name":"Mleko","price":4.30,"category":"groceries"},
                  {"name":"Rabat","price":-1.00,"category":"groceries"},
                  {"name":"Mydło","price":9.00,"category":"personal-care"}]}
        """;

    private static string SuccessEnvelope(string content) => Envelope("stop", content);

    private static string Envelope(string finishReason, string content) => JsonSerializer.Serialize(new
    {
        provider = "OpenAI",
        choices = new[] { new { finish_reason = finishReason, message = new { role = "assistant", content } } },
        usage = new { prompt_tokens = 1446, completion_tokens = 662 },
    });

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static OpenRouterReceiptExtractor CreateExtractor(StubHandler handler, string apiKey = ApiKey)
    {
        var options = new ExtractionOptions { ApiKey = apiKey, BaseUrl = "https://openrouter.test/api/v1" };
        options.Models["gpt"] = Slug;
        return new OpenRouterReceiptExtractor(new HttpClient(handler), Options.Create(options));
    }

    private sealed record SentRequest(byte[] Body, long? ContentLength, string? Authorization);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            // ContentLength comes from TryComputeLength; the body from SerializeToStreamAsync.
            var length = request.Content!.Headers.ContentLength;
            var body = await request.Content.ReadAsByteArrayAsync(ct);
            Requests.Add(new SentRequest(body, length, request.Headers.Authorization?.ToString()));
            return respond(request);
        }
    }
}
