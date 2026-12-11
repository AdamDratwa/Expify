using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Expify.Api.Auth;
using Expify.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Expify.Api.Tests;

public class AuthApiTests(ExpifyApiFactory factory) : IClassFixture<ExpifyApiFactory>
{
    private const string Password = "correct horse battery";

    [Fact]
    public async Task Register_creates_the_account_and_signs_in()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);
        var email = NewEmail();

        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = $"  {email}  ", password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(email, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());

        var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(email, (await me.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());

        // The account is stored in this run's own database, not the development one.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(factory.DatabaseName, db.Database.GetDbConnection().Database);
        Assert.True(await db.Users.AnyAsync(u => u.Email == email));
    }

    [Fact]
    public async Task Duplicate_register_returns_409()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);
        var email = NewEmail();
        await RegisterAsync(client, email);

        using var other = ExpifyApiFactory.CreateApiClient(factory);
        var response = await other.PostAsJsonAsync("/api/auth/register", new { email = email.ToUpperInvariant(), password = Password });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(AuthEndpoints.DuplicateEmailMessage, await ReadDetailAsync(response));
    }

    [Fact]
    public async Task Short_password_returns_400()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = NewEmail(), password = "123456789" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty("password", out _));
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Login_with_the_right_password_returns_200_and_the_cookie_works_on_me()
    {
        var email = await RegisterFreshAccountAsync();
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var response = await LoginAsync(client, email, Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(email, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
        var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_return_the_same_401_message()
    {
        var email = await RegisterFreshAccountAsync();
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var wrongPassword = await LoginAsync(client, email, "not the password");
        var unknownEmail = await LoginAsync(client, NewEmail(), Password);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal(AuthEndpoints.InvalidCredentialsMessage, await ReadDetailAsync(wrongPassword));
        Assert.Equal(AuthEndpoints.InvalidCredentialsMessage, await ReadDetailAsync(unknownEmail));
    }

    [Fact]
    public async Task Sixth_attempt_after_5_failures_is_locked_out_even_with_the_right_password()
    {
        var email = await RegisterFreshAccountAsync();
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var failed = await LoginAsync(client, email, "not the password");
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
            if (attempt < 5)
            {
                Assert.Equal(AuthEndpoints.InvalidCredentialsMessage, await ReadDetailAsync(failed));
            }
        }

        var sixth = await LoginAsync(client, email, Password);

        Assert.Equal(HttpStatusCode.Unauthorized, sixth.StatusCode);
        Assert.Equal(AuthEndpoints.LockedOutMessage, await ReadDetailAsync(sixth));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);
        await RegisterAsync(client, NewEmail());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

        var logout = await client.PostAsync("/api/auth/logout", content: null);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Signed_out_me_returns_401_and_is_not_a_redirect()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Signed_out_unknown_api_route_returns_404()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var response = await client.GetAsync("/api/x");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Health_is_anonymous()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Cookie_is_HttpOnly_and_SameSite_Strict()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);

        var response = await RegisterAsync(client, NewEmail());

        var cookie = Assert.Single(
            response.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("expify.auth=", StringComparison.Ordinal));
        var attributes = cookie.Split(';').Select(a => a.Trim().ToLowerInvariant()).ToArray();
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=strict", attributes);
        // Outside Development the cookie is HTTPS-only.
        Assert.Contains("secure", attributes);
        Assert.Contains(attributes, a => a.StartsWith("expires=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cookie_past_its_14_day_expiry_no_longer_authenticates()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var clockedFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        using var client = ExpifyApiFactory.CreateApiClient(clockedFactory);
        await RegisterAsync(client, NewEmail());

        clock.Advance(TimeSpan.FromDays(13));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

        // Day 13's request may have renewed the sliding cookie to day 27; day 28 is past even that.
        // The server checks the ticket's expiry against the fake clock; the client still sends it.
        clock.Advance(TimeSpan.FromDays(15));
        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Register_and_login_are_rate_limited_per_client()
    {
        await using var limitedFactory = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Auth:RateLimitPerMinute", "3"));
        using var client = ExpifyApiFactory.CreateApiClient(limitedFactory);

        // Register and login share one budget per client.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, NewEmail(), Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, NewEmail(), Password)).StatusCode);
        var shortPassword = await client.PostAsJsonAsync("/api/auth/register", new { email = NewEmail(), password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, shortPassword.StatusCode);

        var limitedLogin = await LoginAsync(client, NewEmail(), Password);
        var limitedRegister = await client.PostAsJsonAsync("/api/auth/register", new { email = NewEmail(), password = Password });

        Assert.Equal(HttpStatusCode.TooManyRequests, limitedLogin.StatusCode);
        Assert.Equal(AuthEndpoints.TooManyRequestsMessage, await ReadDetailAsync(limitedLogin));
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedRegister.StatusCode);
        // Other endpoints are not throttled.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
    }

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    private static async Task<HttpResponseMessage> RegisterAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response;
    }

    private async Task<string> RegisterFreshAccountAsync()
    {
        using var client = ExpifyApiFactory.CreateApiClient(factory);
        var email = NewEmail();
        await RegisterAsync(client, email);
        return email;
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new { email, password });

    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString();
}
