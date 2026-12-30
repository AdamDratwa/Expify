using Expify.Api.Auth;
using Expify.Api.Data;
using Expify.Api.Extraction;
using Expify.Api.Receipts;
using Expify.Api.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen();

// App Service terminates TLS at its front end and forwards plain HTTP.
// Trust X-Forwarded-For/Proto so the app sees the original scheme (Secure cookies, HTTPS redirect).
// The front end's address is not loopback, so the default known networks/proxies must be cleared.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Development reads LocalDB from appsettings.Development.json; production reads the App Service
// connection string named Expify (passwordless, managed identity). Fail at startup, not on first query.
var connectionString = builder.Configuration.GetConnectionString("Expify");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "The database connection string is missing. Set ConnectionStrings:Expify (App Service connection string 'Expify').");
}

// Receipt photos go to Azure Blob in production (managed identity) and to a local folder in
// Development and tests. Like the connection string, fail at startup rather than on the first save.
builder.Services.Configure<PhotoStorageOptions>(builder.Configuration.GetSection(PhotoStorageOptions.SectionName));
var photoStorage = builder.Configuration.GetSection(PhotoStorageOptions.SectionName).Get<PhotoStorageOptions>();
if (!string.IsNullOrWhiteSpace(photoStorage?.BlobServiceUri))
{
    // A typo here would otherwise surface only on the first save, with health still green.
    if (!Uri.TryCreate(photoStorage.BlobServiceUri, UriKind.Absolute, out var blobServiceUri)
        || blobServiceUri.Scheme != Uri.UriSchemeHttps)
    {
        throw new InvalidOperationException(
            "Storage:Photos:BlobServiceUri (App Service setting 'Storage__Photos__BlobServiceUri') must be an " +
            "absolute https URI such as https://<account>.blob.core.windows.net.");
    }

    builder.Services.AddSingleton<IReceiptPhotoStore, BlobReceiptPhotoStore>();
}
else if (!string.IsNullOrWhiteSpace(photoStorage?.LocalPath))
{
    builder.Services.AddSingleton<IReceiptPhotoStore, LocalFolderReceiptPhotoStore>();
}
else
{
    throw new InvalidOperationException(
        "Photo storage is not configured. Set Storage:Photos:BlobServiceUri (App Service setting " +
        "'Storage__Photos__BlobServiceUri') or, for local development, Storage:Photos:LocalPath.");
}

// Retry transient faults: Azure SQL failovers, and error 40613 while a paused free-offer database
// resumes (otherwise the startup migration throws and the app crash-loops).
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));

// Identity's user store and sign-in manager. Passwords are length-based; five wrong passwords lock
// the account for 15 minutes. The username is the email (set by the register endpoint).
builder.Services.AddIdentityCore<AppUser>(options =>
    {
        options.Password.RequiredLength = 10;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredUniqueChars = 1;

        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;

        options.User.RequireUniqueEmail = true;
        // The username is the email, so allow every character a valid address can contain
        // (for example an apostrophe); the register endpoint validates the email format.
        options.User.AllowedUserNameCharacters = string.Empty;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager();

// Identity's application cookie, configured for a JSON API.
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "expify.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    // The dev proxy is plain HTTP; everywhere else the cookie is HTTPS-only.
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.SlidingExpiration = true;
    // Answer with status codes instead of redirecting to a login page: fetch would follow the
    // redirect to the SPA's index.html and see 200.
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});

// Every endpoint requires a signed-in user unless it is explicitly marked AllowAnonymous.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// Register and login are throttled per client IP (the forwarded address on App Service): this slows
// password guessing across accounts and mass registration. Per-account lockout still applies.
// Auth:RateLimitPerMinute (default 10) is read per request so tests can raise or lower it.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        var policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        var message = policy == ReceiptEndpoints.ExtractRateLimitPolicy
            ? ReceiptEndpoints.TooManyExtractsMessage
            : AuthEndpoints.TooManyRequestsMessage;
        return new ValueTask(
            Results.Problem(message, statusCode: StatusCodes.Status429TooManyRequests)
                .ExecuteAsync(context.HttpContext));
    };
    options.AddPolicy(AuthEndpoints.RateLimitPolicy, httpContext =>
    {
        var permitLimit = httpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue("Auth:RateLimitPerMinute", 10);
        return RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    });
    // Receipt extraction calls a paid model, so it is throttled per signed-in account (the limiter
    // runs after authorization, so every caller here has a user id).
    // Receipts:ExtractPerMinute (default 6) is read per request so tests can raise or lower it.
    options.AddPolicy(ReceiptEndpoints.ExtractRateLimitPolicy, httpContext =>
    {
        var permitLimit = httpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue("Receipts:ExtractPerMinute", 6);
        return RateLimitPartition.GetFixedWindowLimiter(
            httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    });
});

// Receipt extraction through OpenRouter, in every environment. A missing key or model alias is not
// checked here: the app still starts (tests and CI have no key), and the call fails with
// ExtractionFailedException, which the endpoints map to 502.
builder.Services.Configure<ExtractionOptions>(builder.Configuration.GetSection(ExtractionOptions.SectionName));
builder.Services.AddHttpClient<IReceiptExtractor, OpenRouterReceiptExtractor>(client =>
{
    // Upper bound for one OpenRouter call; past it the adapter reports a 502.
    client.Timeout = TimeSpan.FromSeconds(90);
    // A receipt reply is a few KB; refuse to buffer anything near this size.
    client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
});

var app = builder.Build();

// Apply pending migrations once, before the app starts listening, in every environment.
// EF design-time tools stop the host at Build(), so `dotnet ef` never reaches this.
using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
}

app.UseForwardedHeaders();

// Browsers must trust the declared content type, never sniff one: a stored receipt photo is
// served from this origin, so it must never be rendered as HTML or script.
app.Use((context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    return next(context);
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    // Swagger UI is a local testing aid only; never served in Production.
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Expify API V1"));
}

app.UseHttpsRedirection();

// The Angular build is copied into wwwroot at publish time, so the SPA and API share one origin.
app.UseDefaultFiles();
app.UseStaticFiles();

// After static files, so the SPA's own files stay public; before the endpoints they protect.
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }))
    .WithName("GetHealth")
    .AllowAnonymous();

app.MapAuthEndpoints();
app.MapReceiptEndpoints();

// Extraction spike endpoint: mapped only in Development, before the /api fallback,
// so production answers 404 for it.
if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/dev/receipts/extract", ExtractReceiptAsync)
        .WithName("DevExtractReceipt")
        // Reject the body while it streams in: 10 MB photo + 64 KB for multipart framing.
        .WithMetadata(new RequestSizeLimitAttribute(10 * 1024 * 1024 + 64 * 1024))
        .DisableAntiforgery()
        // tools/extraction-spike/run-spike.ps1 calls it without a cookie.
        .AllowAnonymous();
}

// Unknown /api routes return 404 instead of falling through to the SPA (anonymous, so a signed-out
// caller sees 404, not 401).
app.MapFallback("/api/{**rest}", () => Results.NotFound())
    .AllowAnonymous();

// Every other unmatched route serves the SPA so Angular deep links work. The app shell is public;
// the data behind /api is not.
app.MapFallbackToFile("index.html")
    .AllowAnonymous();

app.Run();

// The form is read by hand (not bound as IFormFile) so a request without a multipart body gets a
// 400 instead of a 415. The extractor (the same one the production endpoint uses) is resolved at
// request time, after the alias and key checks, which give verbose 400/503 answers here.
static async Task<IResult> ExtractReceiptAsync(
    HttpContext context,
    string? model,
    IOptions<ExtractionOptions> extractionOptions,
    CancellationToken ct)
{
    const long maxPhotoBytes = 10 * 1024 * 1024;
    string[] allowedMediaTypes = ["image/jpeg", "image/png", "image/webp"];

    if (!context.Request.HasFormContentType)
    {
        return Results.Problem("Send a multipart form with a 'photo' file.", statusCode: StatusCodes.Status400BadRequest);
    }

    IFormCollection form;
    try
    {
        form = await context.Request.ReadFormAsync(ct);
    }
    catch (InvalidDataException ex)
    {
        return Results.Problem($"The form could not be read: {ex.Message}", statusCode: StatusCodes.Status400BadRequest);
    }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
    {
        return Results.Problem("The photo is larger than 10 MB.", statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    var photo = form.Files.GetFile("photo");
    if (photo is null || photo.Length == 0)
    {
        return Results.Problem("The 'photo' file is missing or empty.", statusCode: StatusCodes.Status400BadRequest);
    }

    var mediaType = photo.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? string.Empty;
    if (!allowedMediaTypes.Contains(mediaType))
    {
        return Results.Problem(
            $"Unsupported photo type '{mediaType}'. Use {string.Join(", ", allowedMediaTypes)}.",
            statusCode: StatusCodes.Status400BadRequest);
    }

    if (photo.Length > maxPhotoBytes)
    {
        return Results.Problem("The photo is larger than 10 MB.", statusCode: StatusCodes.Status400BadRequest);
    }

    var options = extractionOptions.Value;
    if (!options.TryGetModel(model, out _))
    {
        var known = options.Models.Count == 0 ? "none configured" : string.Join(", ", options.Models.Keys);
        return Results.Problem(
            $"Unknown model alias '{model}'. Known aliases: {known} (Extraction:OpenRouter:Models).",
            statusCode: StatusCodes.Status400BadRequest);
    }

    if (string.IsNullOrWhiteSpace(options.ApiKey))
    {
        return Results.Problem(
            $"The OpenRouter key is not configured. Set {ExtractionOptions.ApiKeyPath} with dotnet user-secrets.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var extractor = context.RequestServices.GetRequiredService<IReceiptExtractor>();

    try
    {
        await using var image = photo.OpenReadStream();
        // The extractor times only its HTTP call and sets ProviderMs itself.
        var receipt = await extractor.ExtractAsync(model!, image, mediaType, ct);
        return Results.Ok(receipt);
    }
    catch (ExtractionFailedException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
    }
}

// Lets WebApplicationFactory<Program> in tests/Expify.Api.Tests see the entry point.
public partial class Program;
