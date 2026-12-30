using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Expify.Api.Tests;

// Sign-in and save helpers shared by the receipt test classes.
internal static class ReceiptTestHelpers
{
    public const string Password = "correct horse battery";

    // Any bytes do: nothing on the server decodes the image.
    public static readonly byte[] PhotoBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5];

    public static MultipartFormDataContent PhotoForm(byte[] bytes, string contentType)
    {
        var photo = new ByteArrayContent(bytes);
        photo.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new MultipartFormDataContent { { photo, "photo", "receipt" } };
    }

    public static Task<HttpResponseMessage> SaveAsync(HttpClient client, object receipt, byte[] photo, string contentType)
    {
        var form = PhotoForm(photo, contentType);
        form.Add(new StringContent(JsonSerializer.Serialize(receipt)), "receipt");
        return client.PostAsync("/api/receipts", form);
    }

    // A client signed in as a fresh account, so no other test's receipts are visible to it.
    public static async Task<HttpClient> SignedInClientAsync(WebApplicationFactory<Program> host)
    {
        var client = ExpifyApiFactory.CreateApiClient(host);
        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new { email = $"user-{Guid.NewGuid():N}@example.test", password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return client;
    }

    public static async Task<Dictionary<string, string[]>> ReadErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
    }
}
