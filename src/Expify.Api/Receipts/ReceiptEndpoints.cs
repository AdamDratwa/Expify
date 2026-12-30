using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Expify.Api.Data;
using Expify.Api.Extraction;
using Expify.Api.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Expify.Api.Receipts;

// The add-receipt flow: extract (stores nothing), save (photo plus reviewed fields), and owner-only
// reads. Every endpoint needs a signed-in user. Every message here is safe to show to the user;
// internal detail goes to the log only.
public static class ReceiptEndpoints
{
    public const string CouldNotReadMessage = "We couldn't read this receipt.";
    public const string PhotoTooLargeMessage = "The photo is larger than 10 MB.";
    public const string TooManyExtractsMessage = "Too many receipts at once. Try again in a minute.";
    public const string PhotoNotStoredMessage = "We couldn't store the photo. Try again later.";
    public const string InvalidMonthMessage = "Use a month in the form yyyy-MM.";

    // Rate-limiter policy for extract (configured in Program.cs).
    public const string ExtractRateLimitPolicy = "extract";

    public const long MaxPhotoBytes = 10 * 1024 * 1024;

    // 10 MB photo + 64 KB for multipart framing and the receipt field.
    private const long MaxRequestBytes = MaxPhotoBytes + 64 * 1024;

    // Allowed photo types and the extension each is stored with. Names never come from client input.
    private static readonly Dictionary<string, string> PhotoExtensions = new(StringComparer.Ordinal)
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp",
    };

    public static IEndpointRouteBuilder MapReceiptEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/receipts").RequireAuthorization();

        // The multipart form is read by hand (not bound as IFormFile), so a request without one gets
        // a 400 rather than a 415, and no antiforgery metadata is needed: the SameSite=Strict cookie
        // is never sent cross-site.
        group.MapPost("/extract", ExtractAsync).WithName("ExtractReceipt")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery()
            .RequireRateLimiting(ExtractRateLimitPolicy);
        group.MapPost("", SaveAsync).WithName("SaveReceipt")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery();
        group.MapGet("/categories", () => Results.Ok(ExtractionPrompt.Categories)).WithName("GetReceiptCategories");
        group.MapGet("/monthly-summary", GetMonthlySummaryAsync).WithName("GetMonthlySummary");
        group.MapGet("/{id:guid}", GetAsync).WithName("GetReceipt");
        group.MapGet("/{id:guid}/photo", GetPhotoAsync).WithName("GetReceiptPhoto");

        return app;
    }

    private static async Task<IResult> ExtractAsync(
        HttpContext context,
        IReceiptExtractor extractor,
        IOptions<ExtractionOptions> extractionOptions,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var (photo, error) = await ReadPhotoAsync(context, ct);
        if (error is not null)
        {
            return error;
        }

        var logger = loggerFactory.CreateLogger(typeof(ReceiptEndpoints).FullName!);
        ExtractedReceipt extracted;
        try
        {
            await using var image = photo!.File.OpenReadStream();
            extracted = await extractor.ExtractAsync(extractionOptions.Value.DefaultModel, image, photo.MediaType, ct);
        }
        catch (ExtractionFailedException ex)
        {
            // The message can hold OpenRouter error text and config paths: log it, never return it.
            logger.LogWarning(ex, "Receipt extraction failed: {Reason}", ex.Message);
            return Results.Problem(CouldNotReadMessage, statusCode: StatusCodes.Status502BadGateway);
        }

        logger.LogInformation(
            "Receipt extracted with {ModelAlias} ({Model}) served by {ServedBy} in {ProviderMs} ms, {InputTokens} input and {OutputTokens} output tokens",
            extracted.ModelAlias, extracted.Model, extracted.ServedBy, extracted.ProviderMs, extracted.InputTokens, extracted.OutputTokens);

        var store = string.IsNullOrWhiteSpace(extracted.Store) ? null : extracted.Store;
        // A date the review form can't show is treated as unread.
        var purchaseDate = ReceiptValidator.ParseDate(extracted.PurchaseDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (store is null && purchaseDate is null && extracted.Total is null && extracted.Items.Count == 0)
        {
            return Results.Problem(CouldNotReadMessage, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        return Results.Ok(new ReceiptFields(
            store,
            purchaseDate,
            extracted.Currency,
            extracted.Total,
            extracted.Items.Select(i => new ReceiptItemFields(i.Name, i.Price, i.Category)).ToList()));
    }

    private static async Task<IResult> SaveAsync(
        HttpContext context,
        AppDbContext db,
        IReceiptPhotoStore photoStore,
        [FromServices] TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var userId = GetUserId(context.User);
        if (userId is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
        }

        var (photo, error) = await ReadPhotoAsync(context, ct);
        if (error is not null)
        {
            return error;
        }

        ReceiptFields? fields = null;
        var json = photo!.Form["receipt"].ToString();
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                fields = JsonSerializer.Deserialize<ReceiptFields>(json, JsonSerializerOptions.Web);
            }
            catch (JsonException)
            {
                fields = null;
            }
        }

        if (fields is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["receipt"] = ["Send the reviewed receipt as JSON in the 'receipt' field."],
            });
        }

        var now = timeProvider.GetUtcNow();
        var errors = ReceiptValidator.Validate(fields, DateOnly.FromDateTime(now.UtcDateTime), out var valid);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var receipt = new Receipt
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Store = valid!.Store,
            PurchaseDate = valid.PurchaseDate,
            Currency = valid.Currency,
            Total = valid.Total,
            PhotoContentType = photo.MediaType,
            CreatedAt = now,
            Items = valid.Items
                .Select((item, position) => new ReceiptItem
                {
                    Position = position,
                    Name = item.Name,
                    Price = item.Price,
                    Category = item.Category,
                })
                .ToList(),
        };
        receipt.PhotoName = $"{userId}/{receipt.Id}.{PhotoExtensions[photo.MediaType]}";

        // Photo first, then the database: a failed insert leaves at worst a short-lived orphan photo,
        // never a receipt without its photo.
        try
        {
            await using var image = photo.File.OpenReadStream();
            await photoStore.SaveAsync(receipt.PhotoName, image, photo.MediaType, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Storage down, a missing container or role, or a failed managed identity sign-in.
            // Nothing is saved yet, so the user can simply try again.
            loggerFactory.CreateLogger(typeof(ReceiptEndpoints).FullName!)
                .LogError(ex, "Could not store photo {PhotoName}", receipt.PhotoName);
            return Results.Problem(PhotoNotStoredMessage, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        db.Receipts.Add(receipt);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            try
            {
                await photoStore.DeleteAsync(receipt.PhotoName, CancellationToken.None);
            }
            catch (Exception deleteError)
            {
                loggerFactory.CreateLogger(typeof(ReceiptEndpoints).FullName!)
                    .LogWarning(deleteError, "Could not delete photo {PhotoName} after a failed receipt insert", receipt.PhotoName);
            }

            throw;
        }

        return Results.Created($"/api/receipts/{receipt.Id}", new ReceiptResponse(
            receipt.Id,
            receipt.Store,
            receipt.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            receipt.Currency,
            receipt.Total,
            valid.Items));
    }

    // Filtered by owner in the query itself: another account's receipt is indistinguishable from a
    // missing one (404, not 403).
    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var userId = GetUserId(user);
        var receipt = await db.Receipts
            .AsNoTracking()
            .Where(r => r.Id == id && r.UserId == userId)
            .Select(r => new
            {
                r.Id,
                r.Store,
                r.PurchaseDate,
                r.Currency,
                r.Total,
                Items = r.Items
                    .OrderBy(i => i.Position)
                    .Select(i => new ReceiptItemResponse(i.Name, i.Price, i.Category))
                    .ToList(),
            })
            .SingleOrDefaultAsync(ct);

        return receipt is null
            ? Results.NotFound()
            : Results.Ok(new ReceiptResponse(
                receipt.Id,
                receipt.Store,
                receipt.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                receipt.Currency.Trim(),
                receipt.Total,
                receipt.Items));
    }

    // The caller's spending in one calendar month of purchase date. The month always comes from the
    // client; the server never infers a "current" month. Both queries filter by owner and the
    // half-open date range in the query itself, which uses the (UserId, PurchaseDate) index.
    private static async Task<IResult> GetMonthlySummaryAsync(
        [FromQuery] string? month,
        ClaimsPrincipal user,
        AppDbContext db,
        CancellationToken ct)
    {
        var from = ParseMonth(month);
        if (from is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["month"] = [InvalidMonthMessage],
            });
        }

        // The year is 2000-2099, so the next month never overflows.
        var start = from.Value;
        var end = start.AddMonths(1);
        var userId = GetUserId(user);
        var receipts = db.Receipts
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.PurchaseDate >= start && r.PurchaseDate < end);

        // Grouped by a constant so count and sum come back in one row; no row means an empty month.
        var totals = await receipts
            .GroupBy(r => 1)
            .Select(g => new { Count = g.Count(), Total = g.Sum(r => r.Total) })
            .SingleOrDefaultAsync(ct);

        var sums = await receipts
            .SelectMany(r => r.Items)
            .GroupBy(i => i.Category)
            .Select(g => new { Category = g.Key, Amount = g.Sum(i => i.Price) })
            .ToListAsync(ct);

        // At most one row per fixed category, so ordering is done here.
        var categories = sums
            .Where(s => s.Amount != 0)
            .OrderByDescending(s => s.Amount)
            .ThenBy(s => CategoryPosition(s.Category))
            .Select(s => new CategoryAmount(s.Category, s.Amount))
            .ToList();

        return Results.Ok(new MonthlySummaryResponse(
            start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            ReceiptValidator.Currency,
            totals?.Total ?? 0m,
            totals?.Count ?? 0,
            categories));
    }

    // Exactly yyyy-MM, year 2000-2099, month 01-12; the first day of that month, or null.
    private static DateOnly? ParseMonth(string? month)
    {
        if (month is not { Length: 7 } || month[4] != '-'
            || month.AsSpan(0, 4).ContainsAnyExceptInRange('0', '9')
            || month.AsSpan(5, 2).ContainsAnyExceptInRange('0', '9'))
        {
            return null;
        }

        var year = int.Parse(month.AsSpan(0, 4), CultureInfo.InvariantCulture);
        var monthNumber = int.Parse(month.AsSpan(5, 2), CultureInfo.InvariantCulture);
        return year is >= 2000 and <= 2099 && monthNumber is >= 1 and <= 12
            ? new DateOnly(year, monthNumber, 1)
            : null;
    }

    private static int CategoryPosition(string category)
    {
        for (var i = 0; i < ExtractionPrompt.Categories.Count; i++)
        {
            if (ExtractionPrompt.Categories[i] == category)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private static async Task<IResult> GetPhotoAsync(
        Guid id,
        HttpContext context,
        AppDbContext db,
        IReceiptPhotoStore photoStore,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var userId = GetUserId(context.User);
        var photoName = await db.Receipts
            .AsNoTracking()
            .Where(r => r.Id == id && r.UserId == userId)
            .Select(r => r.PhotoName)
            .SingleOrDefaultAsync(ct);
        if (photoName is null)
        {
            return Results.NotFound();
        }

        var photo = await photoStore.OpenReadAsync(photoName, ct);
        if (photo is null)
        {
            loggerFactory.CreateLogger(typeof(ReceiptEndpoints).FullName!)
                .LogWarning("Receipt {ReceiptId} has no photo {PhotoName} in the photo store", id, photoName);
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "private, max-age=3600";
        // Results.Stream disposes the stream once the response is written.
        return Results.Stream(photo.Value.Content, photo.Value.ContentType);
    }

    private static string? GetUserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier);

    private sealed record UploadedPhoto(IFormCollection Form, IFormFile File, string MediaType);

    // Reads the multipart form and its 'photo' file, or returns the error to answer with.
    private static async Task<(UploadedPhoto? Photo, IResult? Error)> ReadPhotoAsync(HttpContext context, CancellationToken ct)
    {
        if (!context.Request.HasFormContentType)
        {
            return (null, Results.Problem("Send the photo as a multipart form.", statusCode: StatusCodes.Status400BadRequest));
        }

        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, Results.Problem(PhotoTooLargeMessage, statusCode: StatusCodes.Status413PayloadTooLarge));
        }
        catch (InvalidDataException)
        {
            return (null, Results.Problem("The form could not be read.", statusCode: StatusCodes.Status400BadRequest));
        }

        var file = form.Files.GetFile("photo");
        if (file is null || file.Length == 0)
        {
            return (null, Results.Problem("Choose a photo of the receipt.", statusCode: StatusCodes.Status400BadRequest));
        }

        var mediaType = file.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? string.Empty;
        if (!PhotoExtensions.ContainsKey(mediaType))
        {
            return (null, Results.Problem("Use a JPEG, PNG or WebP photo.", statusCode: StatusCodes.Status400BadRequest));
        }

        // Kestrel enforces the request size limit while the body streams in; this also covers hosts
        // that do not (the test server).
        if (file.Length > MaxPhotoBytes)
        {
            return (null, Results.Problem(PhotoTooLargeMessage, statusCode: StatusCodes.Status413PayloadTooLarge));
        }

        return (new UploadedPhoto(form, file, mediaType), null);
    }
}
