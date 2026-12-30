# Add First Receipt Implementation Plan

## Overview

Build the product's north-star slice (roadmap S-02; PRD FR-002, FR-003, FR-004 and US-01). A signed-in user picks a receipt photo in a phone browser, and the AI reads the store, date, items with a category each, and the total. The user corrects any field, the item prices must add up to the total, and the user saves the receipt with its photo. Only the owner can ever read it back.

This change also settles two questions:
- Roadmap Open Question 6: categories are a fixed list.
- The spike's latency follow-up: the PRD target becomes 20 seconds.

## Current State Analysis

- **Extraction from the F-01 spike:**
  - `IReceiptExtractor`, `ExtractedReceipt`, `ExtractedReceiptItem` and `ExtractionFailedException` live in `src/Expify.Api/Extraction/ReceiptExtraction.cs:7-57`.
  - The prompt, the strict JSON schema and a **provisional** 10-item category list are in `src/Expify.Api/Extraction/ExtractionPrompt.cs:18-30`.
  - The OpenRouter adapter is `src/Expify.Api/Extraction/OpenRouterReceiptExtractor.cs`.
  - Options are bound from `Extraction:OpenRouter` (`ExtractionOptions.cs`).
  - All of this is registered **only in Development** (`Program.cs` inside `if (builder.Environment.IsDevelopment())`). The adapter gets a 90 s `HttpClient` timeout there.
- **Spike endpoint:** `POST /api/dev/receipts/extract` (`Program.cs:176-185`, handler `ExtractReceiptAsync` at `Program.cs:202-282`).
  - It is Development-only and anonymous.
  - It reads the multipart form by hand, allows `image/jpeg|png|webp`, enforces a 10 MB limit while streaming and returns 413.
  - It returns internal error text: the 502 body is `ex.Message`, and the 503 names config keys.
- **Adapter memory and limits:** the adapter holds a photo about four times over (MemoryStream, base64 string, `ToJsonString()`, UTF-8 content), and the response has no size cap. The spike decision flags both before production on B1 (`context/archive/2026-11-04-extraction-provider-spike/decision.md:74`).
- **Spike harness:** `tools/extraction-spike/run-spike.ps1` (params `-ApiBase`, `-Models`, `-ReportPath`; lines 38-46) replays the git-ignored `receipts/` folder, which holds 20 photos plus `truth.csv`, against the dev endpoint.
  - Its default `-ReportPath` points at the now-archived `context/changes/extraction-provider-spike/`.
  - Resizing to 2000 px happens in this script. No browser code resizes photos yet.
- **Data:** `AppDbContext : IdentityDbContext<AppUser>` holds only the Identity tables (migration `20261210110311_InitialIdentity`). `Database.Migrate()` runs at startup (`Program.cs`, after `Build()`), with `EnableRetryOnFailure`.
- **Auth:**
  - A fallback policy requires a signed-in user on every endpoint not marked `AllowAnonymous`.
  - The cookie `expify.auth` is `SameSite=Strict` (S-01).
  - A rate limiter is registered with one named policy, `auth`, partitioned per IP (`Program.cs`, `AuthEndpoints.RateLimitPolicy`).
- **No photo storage:** none exists. `infrastructure.md` plans a private Blob container `receipts` in `rg-expify`. `deploy-plan.md:9` says Blob arrives "with the feature that needs them". Production already reaches Azure SQL through `expify-adr`'s system-assigned managed identity.
- **Frontend:**
  - Today it has only the sign-in, register and home pages (`src/Expify.Web/src/app/pages/`), plus `AuthService`, guards, the 401 interceptor and `api-error.ts` (`src/app/auth/`).
  - All styles are global in `src/styles.scss`, with a `.page` single column at 26rem.
  - Routes are lazy `loadComponent` entries in `app.routes.ts`.
- **Tests:** `tests/Expify.Api.Tests` (xUnit, `WebApplicationFactory<Program>`, environment "Testing", a per-run `Expify_Test_<guid>` database, https client with a cookie jar). CI runs them against a SQL Server container.
- **PRD and README** still say "within 10 seconds" (`prd.md:77`, `README.md:10`).

## Desired End State

- **From the home page,** a signed-in user taps "Add a receipt", picks a photo (camera or gallery), and sees "Reading your receipt…".
  - About 15 s later, typically, a review form shows the store, date, total, and one row per item (name, price, category).
  - Every field is editable, and the user can add or delete item rows.
  - The form shows the difference between the item prices and the total live. Save stays disabled until the difference is 0.00 and the date, the total and at least one item are filled in. The store may be blank.
  - A receipt in any currency other than PLN shows a warning and cannot be saved.
- **If reading fails,** the user sees "We couldn't read this receipt" and can try again, choose another photo, or enter it themselves. Entering it themselves opens an empty form and keeps the photo.
- **Saving** stores the photo and the receipt together, owned by the user, and opens a confirmation page that shows the saved receipt and its photo. No receipt or photo is stored before the user presses Save.
- **Owner isolation:** another account gets 404 for that receipt and its photo, and a signed-out caller gets 401.
- **Storage:** photos go to a private Azure Blob container through the managed identity in production, and to a git-ignored local folder in Development.
- **Docs:** the PRD and README state a 20-second extraction target.

**How to verify:**
- The API integration tests cover the extract and save rules, isolation and failure mapping.
- A local re-measure over the 20 spike receipts meets ≥ 18/20 exact totals and p95 ≤ 20 s.
- The full flow works on a phone against the live site.

### Key Discoveries:

- **The dev endpoint stays (decision: verify locally).** It and the new endpoint must share the same adapter and parsing, so the dev endpoint's handler should call the same extractor and differ only in being anonymous and verbose. The spike harness keeps working unchanged.
- **Antiforgery:** a minimal-API endpoint that binds `IFormFile` gets antiforgery metadata automatically, and without `UseAntiforgery` the request fails. The spike handled this by reading the form by hand and calling `.DisableAntiforgery()` (`Program.cs:182`). The new multipart endpoints do the same. CSRF is still covered: the `SameSite=Strict` cookie is never sent cross-site, as the S-01 review noted (`context/archive/2026-11-12-email-password-sign-in/reviews/impl-review.md`).
- **Categories are already enforced:** the schema `enum` and the adapter's check reject categories outside the list (`OpenRouterReceiptExtractor.cs:238-241`). Making that list permanent (and serving it to the form) is enough. The fixed list is groceries, dining, household, personal-care, health, clothing, electronics, transport, entertainment and other.
- **`ExtractedReceipt` carries run metadata** (`ModelAlias`, `Model`, `ServedBy`, `ProviderMs`, tokens). The browser should get only the receipt fields, while `ProviderMs` and the token counts go to the server log.
- **Rate limiter:** `AddRateLimiter` already exists, so the per-user extract policy is a second named policy beside `auth`. Partition it by the user id claim, not the IP.
- **Test configuration:** the Testing environment reads `UseSetting` values, which is how `ExpifyApiFactory` sets the connection string and `Auth:RateLimitPerMinute`. The photo folder and the extract limit can be set the same way, and a fake extractor can replace the real one with `ConfigureTestServices`.

## What We're NOT Doing

- **Receipt list, edit and delete.** The roadmap parks them. The only read-back is the confirmation page for one receipt.
- **Monthly or category views, totals, charts and limits.** Those are S-03 and S-04.
- **Changing the category list or making it user-editable.** The 10 categories are fixed in code.
- **Other currencies or exchange rates.** PLN only.
- **Measuring extraction from production.** Decision: keep the Development-only endpoint and measure locally. The 90% and 20 s targets are measured from the owner's machine, not from App Service.
- **Frontend unit tests.** Decision: API integration tests only. `app.spec.ts` stays as it is.
- **Server-side image processing.** No resizing, EXIF stripping or thumbnails on the server. The browser resizes before upload.
- **Draft or unsaved-receipt storage, and cleanup jobs.** Extraction stores nothing.
- **Duplicate-receipt detection.**
- **Moving Data Protection keys to Blob.** That is still deferred, as in S-01.
- **Azurite or any local Blob emulator.** Development uses a local folder.

## Implementation Approach

The flow uses two requests, so nothing is persisted before review:

1. **Extract:** `POST /api/receipts/extract` takes the resized photo, calls the shared `IReceiptExtractor`, and returns only the receipt fields. It stores nothing.
2. **Save:** `POST /api/receipts` takes the same photo again plus the reviewed fields as a JSON form field. It validates them, including the rule that items must sum to the total, writes the photo to the photo store, then inserts the receipt and its items in one `SaveChanges`. If the insert fails, it deletes the photo.

Reads are owner-scoped by filtering on the user id in the query itself, and return 404 rather than 403 for another user's receipt.

Photo storage sits behind `IReceiptPhotoStore`, with two implementations chosen by configuration:
- a Blob implementation using `DefaultAzureCredential` (the existing managed identity in production);
- a local-folder implementation for Development and tests.

The startup check fails fast when neither is configured, like the connection-string check.

The frontend adds one gated route for the add flow and one for the confirmation. Photos are resized in the browser to a 2000 px long edge at JPEG quality 85 with EXIF orientation applied. The review form is a reactive form with a `FormArray` of items. All money arithmetic is done in integer grosz.

## Critical Implementation Details

- **Ordering with production:** from the first pushed commit of this change, startup requires photo storage configuration (`Storage:Photos:BlobServiceUri` in production). Do Phase 4 change 1 (Storage account, container, role assignment, app settings) **before the first push of this change**. Otherwise the app fails to start and the deploy smoke test fails, as happened with the database in S-01.
- **Save order:** write the photo first, then the database. If `SaveChanges` throws, delete the photo, then rethrow. The reverse order could leave a receipt whose photo is missing, which is worse than a short-lived orphan blob.
- **Money:** parse amounts as `decimal` with exactly two decimal places on the server. Compare the item sum with the total in exact decimal arithmetic. On the client, convert to integer grosz before summing, because floating point makes 0.1 + 0.2 fail the "difference is 0.00" rule.
- **Errors shown to the browser:** the production extract endpoint must never return `ExtractionFailedException.Message`, which can contain OpenRouter error text and config paths. Log it, and return the fixed user-facing message.

## Phase 1: Receipt data model and photo storage

### Overview

Add the receipt tables and a storage abstraction for photos, both wired at startup, with no endpoints yet.

### Changes Required:

#### 1. Receipt entities and DbContext

**File**: `src/Expify.Api/Data/Receipt.cs`, `src/Expify.Api/Data/ReceiptItem.cs`, `src/Expify.Api/Data/AppDbContext.cs`

**Intent**: Persist a reviewed receipt with its items and its photo reference, owned by one user, in the shape S-03 and S-04 will query: month, category and amounts.

**Contract**:
- `Receipt`:
  - `Id` (Guid)
  - `UserId` (string FK to `AspNetUsers`, required, cascade delete)
  - `Store` (nvarchar(200), null)
  - `PurchaseDate` (`DateOnly`, SQL `date`)
  - `Currency` (char(3), always `PLN`)
  - `Total` (decimal(10,2))
  - `PhotoName` (nvarchar(300); the blob or file name)
  - `PhotoContentType` (nvarchar(50))
  - `CreatedAt` (`DateTimeOffset`)
  - `Items` (a collection)
- `ReceiptItem`:
  - `Id` (int identity)
  - `ReceiptId` (FK, cascade)
  - `Position` (int, 0-based, in printed order)
  - `Name` (nvarchar(200))
  - `Price` (decimal(10,2); may be negative for printed discount lines)
  - `Category` (nvarchar(32))
- Index on `Receipt (UserId, PurchaseDate)`.
- `AppDbContext` gains `DbSet<Receipt> Receipts`. The model configuration lives in `OnModelCreating` after `base.OnModelCreating`.

#### 2. Fixed category list

**File**: `src/Expify.Api/Extraction/ExtractionPrompt.cs`

**Intent**: Make the spike's provisional list permanent. It is the single source for the prompt, the schema, save validation and the form's dropdown.

**Contract**: `ExtractionPrompt.Categories` keeps the same 10 values in the same order. The `PROVISIONAL` comment is replaced by a note that the list is fixed (roadmap question 6, decided in S-02) and that changing it needs a data migration.

#### 3. Initial receipts migration

**File**: `src/Expify.Api/Data/Migrations/<timestamp>_AddReceipts.cs` (plus Designer and the updated snapshot)

**Intent**: Create the two tables additively. It applies at startup like the Identity migration.

**Contract**: generated with `dotnet dotnet-ef migrations add AddReceipts --project src/Expify.Api`. It contains only `CreateTable` and `CreateIndex` for `Receipts` and `ReceiptItems`, with no change to Identity tables.

#### 4. Photo store abstraction and implementations

**File**:
- `src/Expify.Api/Storage/IReceiptPhotoStore.cs`
- `src/Expify.Api/Storage/PhotoStorageOptions.cs`
- `src/Expify.Api/Storage/BlobReceiptPhotoStore.cs`
- `src/Expify.Api/Storage/LocalFolderReceiptPhotoStore.cs`

**Intent**: Store and read back photos by name, without the endpoints knowing where they live.

**Contract**:
- `IReceiptPhotoStore`:
  - `SaveAsync(string name, Stream content, string contentType, CancellationToken)`
  - `OpenReadAsync(string name, CancellationToken)` returns `(Stream Content, string ContentType)?`, or null when the name is missing
  - `DeleteAsync(string name, CancellationToken)`, idempotent
- `PhotoStorageOptions`, bound from `Storage:Photos`:
  - `BlobServiceUri` (for example `https://<account>.blob.core.windows.net`)
  - `Container` (default `receipts`)
  - `LocalPath`
- `BlobReceiptPhotoStore` uses `Azure.Storage.Blobs` with `new DefaultAzureCredential()`. It does not create the container, because the owner creates it in Phase 4. It sets the blob's content type on upload.
- `LocalFolderReceiptPhotoStore` resolves `LocalPath` against the content root, creates the folder, and writes `<name>` plus a sidecar or extension-derived content type. Names must not escape the folder: reject `..` and rooted paths.
- Photo names have the form `<userId>/<receiptId>.<ext>`.

#### 5. Startup wiring and configuration

**File**: `src/Expify.Api/Program.cs`, `src/Expify.Api/Expify.Api.csproj`, `src/Expify.Api/appsettings.Development.json`, `.gitignore`

**Intent**: Pick the store from configuration, and fail fast at startup when none is configured.

**Contract**:
- If `Storage:Photos:BlobServiceUri` is set, register `BlobReceiptPhotoStore` (singleton).
- Otherwise, if `Storage:Photos:LocalPath` is set, register `LocalFolderReceiptPhotoStore`.
- Otherwise throw `InvalidOperationException`, naming the two settings (`Storage__Photos__BlobServiceUri` on App Service).
- `appsettings.Development.json` sets `Storage:Photos:LocalPath` = `App_Data/receipt-photos`, and `.gitignore` gains `src/Expify.Api/App_Data/`.
- Add `Azure.Storage.Blobs` and `Azure.Identity`: latest stable versions supporting `net9.0`, with no known vulnerabilities.

### Success Criteria:

#### Automated Verification:

- API builds: `dotnet build Expify.sln`
- No pending model changes: `dotnet dotnet-ef migrations has-pending-model-changes --project src/Expify.Api` reports none
- Existing tests still pass: `dotnet test Expify.sln`
- No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none
- Starting the API with the `http` profile applies the migration, creating the `Receipts` and `ReceiptItems` tables in LocalDB `Expify`, and `/api/health` returns 200

#### Manual Verification:

- The `Receipts` and `ReceiptItems` tables are visible in LocalDB with the expected columns, `decimal(10,2)` amounts and the `(UserId, PurchaseDate)` index

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human that the manual testing was successful before proceeding to the next phase.

---

## Phase 2: Receipt API and integration tests

### Overview

Expose extract, save and the owner-only reads behind sign-in. Make the adapter fit for production. Cover the rules with integration tests.

### Changes Required:

#### 1. Production extractor registration and memory fix

**File**: `src/Expify.Api/Program.cs`, `src/Expify.Api/Extraction/OpenRouterReceiptExtractor.cs`, `src/Expify.Api/Extraction/ExtractionOptions.cs`

**Intent**: Register the extractor in every environment, and stop it holding a photo four times or buffering an unbounded response.

**Contract**:
- `ExtractionOptions` binding and `AddHttpClient<IReceiptExtractor, OpenRouterReceiptExtractor>` (90 s timeout) move out of the Development-only block.
- The request body is written with `Utf8JsonWriter` straight into the request content, so peak memory is at most about 2× the photo plus base64.
- `HttpClient.MaxResponseContentBufferSize` is set to 4 MB.
- `ExtractionOptions` gains `DefaultModel` (default `gpt`), used by the production endpoint.
- The adapter's public behaviour and `ExtractionFailedException` semantics are unchanged.

#### 2. Receipt endpoints

**File**: `src/Expify.Api/Receipts/ReceiptEndpoints.cs`, `src/Expify.Api/Receipts/ReceiptContracts.cs`, `src/Expify.Api/Receipts/ReceiptValidator.cs`, `src/Expify.Api/Program.cs`

**Intent**: The API the add-receipt flow needs. Every endpoint is behind sign-in (the fallback policy) and is mapped before the `/api/{**rest}` fallback.

**Contract**:
- `POST /api/receipts/extract`: multipart with a `photo` file. The form is read by hand, and the endpoint carries `.DisableAntiforgery()` and a `RequestSizeLimit` of 10 MB + 64 KB.
  - Allowed types: `image/jpeg`, `image/png`, `image/webp`.
  - It calls the extractor with `DefaultModel`.
  - It returns 200 with `{ store, purchaseDate, currency, total, items: [{ name, price, category }] }` and no run metadata. A `purchaseDate` that is not a valid `yyyy-MM-dd` comes back as null.
  - It logs `ProviderMs`, `ServedBy` and token counts at Information level.
- `POST /api/receipts`: multipart with `photo` (same types and limit) and `receipt`, a JSON string with the same shape as the extract response.
  - It validates (see change 3), stores the photo as `<userId>/<newId>.<ext>`, inserts the receipt, and deletes the photo if the insert throws.
  - It returns 201 with `Location: /api/receipts/{id}` and the saved receipt.
- `GET /api/receipts/{id}`: returns the receipt with `id`, `store`, `purchaseDate`, `currency`, `total` and `items` ordered by position. It is filtered by the caller's user id, and returns 404 when the receipt is missing or belongs to someone else.
- `GET /api/receipts/{id}/photo`: streams the photo with its content type and `Cache-Control: private, max-age=3600`. It has the same owner filter and 404 rule.
- `GET /api/receipts/categories`: returns `ExtractionPrompt.Categories` in order.
- Rate limiting: a named policy `extract`, a fixed window per user id (`Receipts:ExtractPerMinute`, default 6) on the extract endpoint only, answering 429 with "Too many receipts at once. Try again in a minute."

**Status codes and messages (fixed text, no internal detail):**

| Case | Status | Message |
| --- | --- | --- |
| No multipart body, missing or empty photo, unsupported type | 400 | Problem with a plain message |
| Photo over 10 MB | 413 | "The photo is larger than 10 MB." |
| `ExtractionFailedException` | 502 | "We couldn't read this receipt." (details logged at Warning) |
| Store, date and total all null and no items | 422 | "We couldn't read this receipt." |
| Validation failure on save | 400 | `ValidationProblem` keyed by field (`purchaseDate`, `total`, `currency`, `items`, `items[2].price`, …) |

#### 3. Save validation rules

**File**: `src/Expify.Api/Receipts/ReceiptValidator.cs`

**Intent**: Enforce the decisions server-side, so a modified client can't save bad data.

**Contract**:
- `purchaseDate`: required. It must be a valid `yyyy-MM-dd`, not after tomorrow (UTC) and not before 2000-01-01.
- `total`: required, greater than 0, at most 1,000,000.00, with at most 2 decimal places.
- `currency`: must be `PLN`, case-insensitive. The value is stored as `PLN`.
- `store`: optional, trimmed, at most 200 characters, and stored as null when empty.
- `items`: between 1 and 200 entries.
  - Each `name` is required, trimmed, at most 200 characters.
  - Each `price` is required, non-zero, with an absolute value of at most 1,000,000.00 and at most 2 decimal places.
  - Each `category` must be in `ExtractionPrompt.Categories`.
- The sum of item prices must equal `total` exactly. The error goes on `items`: "Item prices add up to X; the total is Y."
- A `receipt` field that is not valid JSON returns 400.

#### 4. Development endpoint shares the adapter

**File**: `src/Expify.Api/Program.cs`

**Intent**: Keep `/api/dev/receipts/extract` for the local re-measure, now resolving the same production-registered extractor.

**Contract**:
- The route, its anonymity, its `model` query parameter, its verbose errors and its Development-only mapping are unchanged.
- Its handler no longer depends on a Development-only registration.

#### 5. Integration tests

**File**: `tests/Expify.Api.Tests/ReceiptApiTests.cs`, `tests/Expify.Api.Tests/FakeReceiptExtractor.cs`, `tests/Expify.Api.Tests/ExpifyApiFactory.cs`

**Intent**: Prove the rules, the isolation and the error mapping without calling OpenRouter.

**Contract**:
- The factory sets `Storage:Photos:LocalPath` to a per-run temp folder (deleted on dispose) and raises `Receipts:ExtractPerMinute`.
- The factory replaces `IReceiptExtractor` with `FakeReceiptExtractor`, which a test can program to return a receipt, an all-null receipt, or throw `ExtractionFailedException` with a message that contains "secret-detail".
- Tests cover:
  - signed-out 401 on all five endpoints;
  - extract success shape with no metadata fields;
  - extract failure → 502 with a body that does not contain "secret-detail";
  - all-null → 422;
  - missing photo → 400 and bad type → 400;
  - over 10 MB → 413;
  - the extract rate limit → 429 (with a lowered limit through `WithWebHostBuilder`);
  - save → 201, then GET returns the same fields and GET photo returns the same bytes and content type;
  - a second account gets 404 on both GETs;
  - the sum rule (a mismatch gives 400 on `items`);
  - a negative discount line that balances saves;
  - non-PLN → 400;
  - unknown category → 400;
  - missing date → 400 and total ≤ 0 → 400;
  - zero items → 400;
  - categories endpoint returns the 10 values in order.

### Success Criteria:

#### Automated Verification:

- API builds: `dotnet build Expify.sln`
- All API tests pass, including the new receipt tests: `dotnet test Expify.sln`
- No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none
- With the API on the `http` profile, signed out, `POST /api/receipts/extract` returns 401 and `/api/dev/receipts/extract?model=unknown` with a photo still returns 400

#### Manual Verification:

- Signed in locally (curl or Swagger with the cookie), extracting a real receipt photo returns fields within about 20 s and the response has no model metadata. Saving it writes a file under `src/Expify.Api/App_Data/receipt-photos/<userId>/` and rows in LocalDB.

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human that the manual testing was successful before proceeding to the next phase.

---

## Phase 3: Angular add-receipt flow

### Overview

The user-facing flow on a phone: pick a photo, wait, review and correct it, save it, and see the result.

### Changes Required:

#### 1. Receipts API client and photo resize

**File**: `src/Expify.Web/src/app/receipts/receipts.service.ts`, `src/Expify.Web/src/app/receipts/image-resize.ts`, `src/Expify.Web/src/app/receipts/receipt.ts`

**Intent**: One place for the receipt HTTP calls, and a browser resize that keeps uploads small and fast.

**Contract**:
- `ReceiptsService` (root-provided) exposes:
  - `categories()`, cached;
  - `extract(photo: Blob)`;
  - `save(photo: Blob, receipt: ReceiptDraft)`, which returns the saved receipt;
  - `get(id)`;
  - `photoUrl(id)`.
- Multipart uses `FormData` with field names `photo` and `receipt` (a JSON string).
- `resizeForUpload(file: File): Promise<Blob>` decodes with `createImageBitmap(file, { imageOrientation: 'from-image' })`, scales so the long edge is ≤ 2000 px (never upscaling), and encodes `image/jpeg` at quality 0.85 through a canvas.
- `receipt.ts` holds the TypeScript types for the API shapes.

#### 2. Add-receipt page

**File**: `src/Expify.Web/src/app/pages/add-receipt/add-receipt.ts`, `src/Expify.Web/src/app/pages/add-receipt/add-receipt.html`

**Intent**: Drive the flow as explicit states, so the phone UI always shows exactly one clear step.

**Contract**:
- State signal values:
  - `pick`: `<input type="file" accept="image/*">` with a large "Choose a receipt photo" control.
  - `reading`: "Reading your receipt… this usually takes about 15 seconds", with a spinner. No cancel is needed.
  - `failed`: "We couldn't read this receipt." plus three buttons, "Try again" (same resized photo), "Choose another photo" and "Enter it yourself" (empty form, photo kept).
  - `review`: the form.
  - `saving`: the form disabled.
- On save success, navigate to `/receipts/:id`.
- A 413, 429 or 400 from extract shows its message in the `failed` state.
- A save 400 shows the validation messages above the form through `apiErrorMessages`.

#### 3. Review form

**File**: same component (or `src/Expify.Web/src/app/pages/add-receipt/receipt-form.*` if it grows past readable size)

**Intent**: Let the user correct everything, and make the total rule visible rather than a surprise on Save.

**Contract**:
- A reactive form:
  - `store` (optional);
  - `purchaseDate` (`type="date"`, required);
  - `total` (text with `inputmode="decimal"`, required, > 0);
  - a `FormArray` of items, each with `name` (required), `price` (required, non-zero) and `category` (a `<select>` from `categories()`).
- Amount inputs accept a comma or a dot and up to two decimals.
- "Add item" appends an empty row, and each row has a "Remove" button. The last row can be removed, but Save then needs at least one row.
- A live line shows "Items: X · Total: Y · Difference: Z" in PLN, computed in integer grosz. It is highlighted when Z ≠ 0.
- If the extracted currency is not PLN, a warning reads "Only receipts in PLN can be saved." and Save stays disabled.
- Save is enabled only when the form is valid, the difference is 0, there is at least one item, and the currency is PLN.

#### 4. Confirmation page, routes and home link

**File**: `src/Expify.Web/src/app/pages/receipt/receipt.ts`, `src/Expify.Web/src/app/pages/receipt/receipt.html`, `src/Expify.Web/src/app/app.routes.ts`, `src/Expify.Web/src/app/pages/home/home.html`, `src/Expify.Web/src/styles.scss`

**Intent**: Show what was saved, and give the user a way to start the flow.

**Contract**:
- Routes: `receipts/new` → add-receipt and `receipts/:id` → receipt, both with `canActivate: [authGuard]` and lazy `loadComponent`. They are added before `**`.
- The receipt page shows the store (or "Unknown store"), the date, the total and the item list with categories, plus `<img src="/api/receipts/{id}/photo" alt="Receipt photo">` at full column width. It has links to "Add another receipt" and "Home".
- Home gains an "Add a receipt" link button.
- New styles go in global `styles.scss`: item rows, the difference line, the warning and the state panels. Everything stays usable at 360 px with no horizontal scroll.

### Success Criteria:

#### Automated Verification:

- Frontend tests pass: `npx ng test --watch=false` (in `src/Expify.Web`)
- Production build passes within budgets: `npm run build` (in `src/Expify.Web`)
- Formatting is clean: `npx prettier --check .` (in `src/Expify.Web`)
- API tests still pass: `dotnet test Expify.sln`

#### Manual Verification:

- Locally with the API (`http` profile) and `npm start`, signed in, "Add a receipt" with a real photo shows "Reading your receipt…", then a filled review form
- Editing a price shows a non-zero difference and disables Save. Fixing it re-enables Save. Adding and removing an item row both work.
- Saving opens the receipt page with the right fields and the photo. Opening that receipt's URL while signed in as a second account shows a not-found result, not the receipt.
- With the OpenRouter key temporarily removed from user secrets, extraction shows "We couldn't read this receipt." "Enter it yourself" then lets you fill and save the receipt with the photo.
- At 360 px width in dev tools, every step is usable with no horizontal scroll. A photo taken in portrait shows upright in the saved receipt.

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human that the manual testing was successful before proceeding to the next phase.

---

## Phase 4: Azure setup, docs and go-live

### Overview

Provision photo storage and the extraction settings in production, update the docs and the PRD target, re-measure extraction locally, and verify on a phone.

### Changes Required:

#### 1. Storage account, role and app settings (user action)

**File**: — (Azure resources and App Service configuration)

**Intent**: Give production a private photo store and the extraction settings. Do this **before the first push of this change** (see Critical Implementation Details).

**Contract**: You (the user) create or set:
- **Storage account:** in `rg-expify`, Poland Central, StorageV2, Standard LRS, Hot tier, with "Allow Blob anonymous access" off.
- **Container:** a private `receipts` container.
- **Role:** `expify-adr`'s system-assigned managed identity gets **Storage Blob Data Contributor**, scoped to the storage account or the `receipts` container.
- **App settings on `expify-adr`:**
  - `Storage__Photos__BlobServiceUri` = `https://<account>.blob.core.windows.net`
  - `Extraction__OpenRouter__ApiKey`
  - `Extraction__OpenRouter__Models__gpt` = `openai/gpt-6.1-sol`

The agent may verify names only, for example `az webapp config appsettings list -g rg-expify -n expify-adr --query [].name`, never values.

#### 2. PRD and documentation

**File**: `context/foundation/prd.md`, `README.md`, `AGENTS.md`

**Intent**: Record the 20-second target decided in the spike, and keep the onboarding docs true now that receipts exist.

**Contract**:
- **PRD:** the NFR becomes "After a receipt photo is uploaded, the extracted fields appear within 20 seconds."
- **README:**
  - The MVP feature line changes to "within about 20 seconds".
  - The Status line notes that adding a receipt works.
  - "Run the API" mentions the local photo folder (`App_Data/receipt-photos`) and that extraction needs `Extraction:OpenRouter:ApiKey` in user secrets.
  - The tech-stack table gains a "Photo storage" row (Azure Blob through the managed identity).
- **AGENTS.md:**
  - Project Structure gains `Receipts/` and `Storage/`.
  - A hard rule: photo storage must be configured (`Storage:Photos:BlobServiceUri` or `LocalPath`) or startup fails.
  - A note that receipt reads must filter by the caller's user id.

#### 3. Local re-measure

**File**: `context/changes/add-first-receipt/extraction-remeasure.md` (generated report)

**Intent**: Check the 90% and 20 s targets on the full 20-receipt set, through the shared adapter, before calling the slice done.

**Contract**:
- Run `tools/extraction-spike/run-spike.ps1 -Models gpt -ReportPath context/changes/add-first-receipt/extraction-remeasure.md` against the local API (`http` profile).
- Accept if at least 18 of 20 totals are exact and p95 ≤ 20 s.
- If it falls short, record the result and stop for the owner's decision, as the spike decision requires.

### Success Criteria:

#### Automated Verification:

- Docs updated: `grep -n "20 seconds" context/foundation/prd.md README.md` finds both files
- All local checks still pass: `dotnet test Expify.sln`, `npx ng test --watch=false` and `npm run build` (in `src/Expify.Web`)
- After the user pushes: a signed-out `POST https://expify-adr.azurewebsites.net/api/receipts/extract` returns 401, and `/api/health` returns 200

#### Manual Verification:

- The Storage account and private `receipts` container exist, `expify-adr`'s managed identity has Storage Blob Data Contributor, and the three app settings are set (names verified)
- The local re-measure report shows ≥ 18/20 exact totals and p95 ≤ 20 s
- The GitHub Actions run for the push is green, including `Test API` and the health smoke test
- On a phone, on the live site: add a receipt from the camera, correct a field, save it, and see the receipt page with its photo. The photo appears as a blob under `<userId>/` in the `receipts` container.
- A second account opening the first account's receipt URL on the live site gets the not-found result

**Implementation Note**: After completing this phase and all automated verification passes, pause for the human's final confirmation.

---

## Testing Strategy

### Unit Tests:

- None added (decision: API integration tests only). The rules live in the API and are covered by integration tests. The frontend difference and Save-blocking logic is checked by hand in Phase 3.

### Integration Tests:

- `tests/Expify.Api.Tests/ReceiptApiTests.cs` runs against real SQL Server (LocalDB locally, the container in CI), a fake extractor, and the real local-folder photo store in a temp folder. It covers:
  - sign-in required on every receipt endpoint;
  - extract shape and failure mapping, with no internal detail leaked;
  - upload limits;
  - the per-user extract rate limit;
  - a save and read-back round trip, including photo bytes;
  - owner isolation (404 for another account);
  - the items-sum rule, including a negative discount line;
  - PLN only, required fields and category validation;
  - the categories list.

### Manual Testing Steps:

1. Locally, walk through pick, reading, review, edit until the difference is 0, save and the receipt page on a 360 px viewport.
2. Locally, force an extraction failure and save through "Enter it yourself".
3. Run the 20-receipt re-measure through the dev endpoint.
4. On the live site from a phone, add a receipt with the camera and confirm the blob and the second-account 404.

## Performance Considerations

- **Latency:** extraction takes about 15 s per receipt (spike). The UI is designed for 20 s, and the server timeout stays at 90 s. The browser resize to ≤ 2000 px keeps input tokens around 1k, which the spike showed is what keeps latency down.
- **Memory:** with the request written through `Utf8JsonWriter` and a 4 MB response cap, a 10 MB worst-case upload costs roughly 25–30 MB of transient memory instead of 80–100 MB. Typical resized uploads are about 0.5–1.5 MB.
- **Cost:** the per-user extract limit (6/min) caps cost from a stuck client or a compromised account at about 0.07 USD per minute.
- **Read path:** photos stream from Blob to the response without buffering.

## Migration Notes

- `AddReceipts` is additive: two new tables, no change to existing ones. It applies at startup in production on the first push. There is no data to migrate.
- Rollback means redeploying the previous artifact. The extra tables are harmless to the S-01 build.

## References

- Roadmap item: `context/foundation/roadmap.md` (S-02 `add-first-receipt`; Open Question 6)
- PRD: `context/foundation/prd.md` (FR-002, FR-003, FR-004, US-01, NFRs, Success Criteria §Guardrails)
- Spike decision and inherited contract: `context/archive/2026-11-04-extraction-provider-spike/decision.md` ("What S-02 inherits", "Follow-ups")
- Infrastructure: `context/foundation/infrastructure.md` (Blob Storage `receipts` container, Secrets)
- Previous change: `context/archive/2026-11-12-email-password-sign-in/` (fallback policy, rate limiter, test factory, SameSite CSRF reasoning)
- Code: `src/Expify.Api/Extraction/*`, `src/Expify.Api/Program.cs:176-282`, `tools/extraction-spike/run-spike.ps1:38-46`

## Progress

> Convention: `- [ ]` pending, `- [x]` done. Append ` — <commit sha>` when a step lands. Do not rename step titles. See `references/progress-format.md`.

### Phase 1: Receipt data model and photo storage

#### Automated

- [x] 1.1 API builds: `dotnet build Expify.sln` — 6486549
- [x] 1.2 No pending model changes: `dotnet dotnet-ef migrations has-pending-model-changes --project src/Expify.Api` reports none — 6486549
- [x] 1.3 Existing tests still pass: `dotnet test Expify.sln` — 6486549
- [x] 1.4 No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none — 6486549
- [x] 1.5 Starting the API with the `http` profile creates the `Receipts` and `ReceiptItems` tables in LocalDB `Expify`, and `/api/health` returns 200 — 6486549

#### Manual

- [x] 1.6 The `Receipts` and `ReceiptItems` tables are visible in LocalDB with the expected columns, `decimal(10,2)` amounts and the `(UserId, PurchaseDate)` index — 6486549

### Phase 2: Receipt API and integration tests

#### Automated

- [x] 2.1 API builds: `dotnet build Expify.sln` — b958189
- [x] 2.2 All API tests pass, including the new receipt tests: `dotnet test Expify.sln` — b958189
- [x] 2.3 No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none — b958189
- [x] 2.4 Signed out, `POST /api/receipts/extract` returns 401 and `/api/dev/receipts/extract?model=unknown` with a photo still returns 400 — b958189

#### Manual

- [x] 2.5 Signed in locally, extracting a real receipt returns fields within about 20 s with no model metadata, and saving it writes a photo under `App_Data/receipt-photos/<userId>/` and rows in LocalDB — b958189

### Phase 3: Angular add-receipt flow

#### Automated

- [x] 3.1 Frontend tests pass: `npx ng test --watch=false` — 36d6fc4
- [x] 3.2 Production build passes within budgets: `npm run build` — 36d6fc4
- [x] 3.3 Formatting is clean: `npx prettier --check .` — 36d6fc4
- [x] 3.4 API tests still pass: `dotnet test Expify.sln` — 36d6fc4

#### Manual

- [x] 3.5 "Add a receipt" with a real photo shows "Reading your receipt…", then a filled review form — 36d6fc4
- [x] 3.6 A wrong price shows a non-zero difference and disables Save; fixing it re-enables Save; adding and removing item rows works — 36d6fc4
- [x] 3.7 Saving opens the receipt page with the right fields and photo; a second account opening that URL sees a not-found result — 36d6fc4
- [x] 3.8 With the OpenRouter key removed, extraction shows "We couldn't read this receipt." and "Enter it yourself" saves the receipt with the photo — 36d6fc4
- [x] 3.9 At 360 px every step is usable with no horizontal scroll, and a portrait photo shows upright in the saved receipt — 36d6fc4

### Phase 4: Azure setup, docs and go-live

#### Automated

- [x] 4.1 Docs updated: `grep -n "20 seconds" context/foundation/prd.md README.md` finds both files — 448bb10
- [x] 4.2 All local checks still pass: `dotnet test Expify.sln`, `npx ng test --watch=false`, `npm run build` — 448bb10
- [x] 4.3 After the push, a signed-out `POST https://expify-adr.azurewebsites.net/api/receipts/extract` returns 401, and `/api/health` returns 200 — 3f5c197

#### Manual

- [x] 4.4 The Storage account and private `receipts` container exist, the managed identity has Storage Blob Data Contributor, and the three app settings are set (names verified) — 448bb10
- [x] 4.5 The local re-measure shows ≥ 18/20 exact totals and p95 ≤ 20 s — 448bb10
  - Not met: 13 receipts (12/13 exact totals, 10/13 within 20 s); risk accepted by the owner, see [extraction-remeasure-decision.md](extraction-remeasure-decision.md).
- [x] 4.6 The GitHub Actions run for the push is green, including `Test API` and the health smoke test — 3f5c197
- [x] 4.7 On a phone, the live site's add, correct, save and receipt-page flow works, and the photo is a blob under `<userId>/` in `receipts` — 3f5c197
- [x] 4.8 A second account opening the first account's receipt URL on the live site gets the not-found result — 3f5c197
