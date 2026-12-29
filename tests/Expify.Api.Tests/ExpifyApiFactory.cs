using Expify.Api.Data;
using Expify.Api.Extraction;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Expify.Api.Tests;

// Hosts the API against its own SQL Server database for one test run. EXPIFY_TEST_SQL points at the
// server (CI: a SQL Server container); without it, LocalDB. Startup migration creates the database,
// and DisposeAsync deletes it.
//
// The environment is "Testing", so the cookie is Secure (as in production) and clients must use an
// https base address; see CreateApiClient.
public sealed class ExpifyApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string LocalDbServer =
        @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";

    public ExpifyApiFactory()
    {
        var server = Environment.GetEnvironmentVariable("EXPIFY_TEST_SQL");
        var builder = new SqlConnectionStringBuilder(string.IsNullOrWhiteSpace(server) ? LocalDbServer : server)
        {
            InitialCatalog = $"Expify_Test_{Guid.NewGuid():N}",
        };
        ConnectionString = builder.ConnectionString;
        DatabaseName = builder.InitialCatalog;
        PhotoFolder = Path.Combine(Path.GetTempPath(), $"expify-test-photos-{Guid.NewGuid():N}");
    }

    public string ConnectionString { get; }

    public string DatabaseName { get; }

    // Startup requires a photo store; tests use the local-folder store in a per-run temp folder.
    public string PhotoFolder { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting is visible to the top-level ConnectionStrings:Expify read in Program.cs.
        builder.UseSetting("ConnectionStrings:Expify", ConnectionString);
        // Every test shares one server and one client address; keep the auth rate limit out of the way.
        // Register_and_login_are_rate_limited_per_client lowers it again.
        builder.UseSetting("Auth:RateLimitPerMinute", "1000");
        builder.UseSetting("Storage:Photos:LocalPath", PhotoFolder);
        // Likewise for the per-account extract limit; ReceiptApiTests lowers it for its own test.
        builder.UseSetting("Receipts:ExtractPerMinute", "1000");
        // No test calls OpenRouter.
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IReceiptExtractor>();
            services.AddSingleton<IReceiptExtractor>(Extractor);
        });
    }

    // The extractor every host built from this factory uses (including WithWebHostBuilder copies).
    public FakeReceiptExtractor Extractor { get; } = new();

    // HTTPS so the Secure cookie is stored and sent back; no auto-redirect so a 401 is never hidden
    // behind a followed redirect.
    public static HttpClient CreateApiClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        using (var scope = Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();

        // Best effort: a leftover temp folder must not fail the run.
        try
        {
            if (Directory.Exists(PhotoFolder))
            {
                Directory.Delete(PhotoFolder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
