<!-- IMPL-REVIEW-REPORT -->
# Implementation Review: Add first receipt

- **Plan**: context/changes/add-first-receipt/plan.md
- **Scope**: Full plan
- **Reviewed phases**: 1, 2, 3, 4
- **Date**: 2026-12-30
- **Verdict**: NEEDS ATTENTION
- **Findings**: 0 critical, 4 warnings, 6 observations

## Verdicts

| Dimension | Verdict |
|-----------|---------|
| Plan Adherence | PASS |
| Scope Discipline | PASS |
| Safety & Quality | WARNING |
| Architecture | PASS |
| Pattern Consistency | PASS |
| Success Criteria | WARNING |

Notes:
- **Plan adherence.** Every planned change in Phases 1–4 matches the plan. All reported adaptations were checked and are harmless. No "What We're NOT Doing" boundary was crossed.
- **Checked and clean:**
  - owner filtering and 404 on both GETs;
  - photo names built on the server;
  - CSRF, given the SameSite=Strict cookie;
  - the extract rate-limit key;
  - nothing internal reaching the browser;
  - the cancellation path on save;
  - the base64 chunking and Content-Length of the streamed request;
  - the HttpClient timeout against the App Service 230 s limit;
  - no N+1 queries;
  - the photo stream is disposed;
  - no `innerHTML` in the Angular templates;
  - Save cannot be double-submitted.
- **Success criteria, re-run 2026-12-30:**
  - API build: 0 warnings. It was built into a scratch folder, because the owner's running API locked `bin/`.
  - `dotnet test`: 39/39.
  - Vulnerable packages: none.
  - `ng test`: 2/2.
  - `npm run build`: 256.60 kB, within budget.
  - Prettier: clean.
  - The "20 seconds" text is in the PRD and README.
  - `has-pending-model-changes` couldn't build while the API was running. `Data/` hasn't changed since Phase 1, when it passed.
  - Live checks 4.3 were verified 2026-12-30: health 200, signed-out extract and categories 401.
- **Supersedes the Phase 1 review.** This report replaces `impl-review-phase-1.md`. Its F1 is folded into F4 here, F2 into F9, and F3 and F4 into F10.
- **Minor items not raised as findings:**
  - The photo's `Cache-Control: private, max-age=3600` keeps it cached for an hour after sign-out on a shared device.
  - The adapter's `MemoryStream` grows without an initial capacity.
  - `"1 234,56"`, with a space, is rejected as an amount.
  - The receipt page has no error state for a missing photo.
  - The dev endpoint duplicates the upload check and returns 400 instead of 413 when a photo is over 10 MB.
  - A 401 during save loses the review form.
  - README still says the first run creates "the Identity tables".

## Findings

### F1 — Paid extraction has no overall cap

- **Severity**: ⚠️ WARNING
- **Impact**: 🔎 MEDIUM — real tradeoff; pause to reason through it
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:157-169, src/Expify.Api/Auth/AuthEndpoints.cs:29
- **Detail**: Extract is limited to 6 calls a minute per account, and that key can't be spoofed. But registration is open, at 10 a minute per IP. One client can therefore create many accounts and multiply paid OpenRouter calls, and there is no app-wide or daily limit. The site is public now.
- **Fix A ⭐ Recommended**: Set a spending limit on the OpenRouter key in the OpenRouter dashboard. No code change.
  - Strength: It caps the real risk, money, in minutes, and also covers a leaked key.
  - Tradeoff: When the cap is reached, extraction fails for everyone until it resets; users can still enter receipts by hand.
  - Confidence: HIGH — the key's dashboard supports a credit limit.
  - Blind spot: The right amount depends on how much you expect to use.
- **Fix B**: Also add an app-wide fixed-window limiter on extract, for example 30 a minute, or a daily cap per user.
  - Strength: Bounds abuse in the app itself, independent of the provider.
  - Tradeoff: More code and tests; a global limit can block the real user during abuse.
  - Confidence: MED — it fits the existing `AddRateLimiter` setup.
  - Blind spot: No usage figures to size it.
- **Decision**: SKIPPED

### F2 — Progress 4.5 is ticked although its acceptance rule wasn't met

- **Severity**: ⚠️ WARNING
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Success Criteria
- **Location**: context/changes/add-first-receipt/plan.md (Progress 4.5)
- **Detail**: Row 4.5 reads "≥ 18/20 exact totals and p95 ≤ 20 s" and is ticked. The run used 13 receipts. Accuracy passed (12/13), but latency failed (10/13 within 20 s, p95 "error"), and the owner accepted the risk in `extraction-remeasure-decision.md`. A later reader of the plan would think the target was met.
- **Fix**: Add an indented note under row 4.5: "Not met: 13 receipts, 10/13 within 20 s; risk accepted, see extraction-remeasure-decision.md." Keep the row title unchanged.
- **Decision**: FIXED — note added under Progress 4.5

### F3 — The real OpenRouter adapter has no tests

- **Severity**: ⚠️ WARNING
- **Impact**: 🔎 MEDIUM — real tradeoff; pause to reason through it
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Extraction/OpenRouterReceiptExtractor.cs:98-198
- **Detail**: Every test replaces the adapter with `FakeReceiptExtractor`. Nothing exercises the hand-written streamed body: 48 KB base64 chunks, a precomputed Content-Length, closing bytes `"}}]}]}`, and reply parsing. It is correct today (checked by hand, and the live phone flow works). A later edit could break it, though, and the only symptom would be a production-only 502 "We couldn't read this receipt."
- **Fix**: Add tests that run the adapter against a stub `HttpMessageHandler`:
  - photo sizes 0, 1, 2 and 3 bytes, and 48 KB ±1: the body parses as JSON, the decoded image equals the input, and Content-Length equals the bytes sent;
  - a few reply shapes: an error status, a non-`stop` finish reason, a fenced reply, a schema mismatch.
  - Strength: Locks down the riskiest hand-written code with no network calls.
  - Tradeoff: This is a new test style: unit tests of an adapter, where the project so far has only integration tests. It is about 150 lines.
  - Confidence: HIGH — the adapter takes an `HttpClient` through DI.
  - Blind spot: None significant.
- **Decision**: FIXED. `tests/Expify.Api.Tests/OpenRouterReceiptExtractorTests.cs` adds 22 tests:
  - request body checks for 8 photo sizes;
  - field and metadata mapping;
  - a fenced reply;
  - 10 bad-reply shapes;
  - a transport failure;
  - failures before any call.

  The break-check went red when the chunk size was changed to 49153 and when the finish-reason check was disabled. 61 of 61 tests pass.

### F4 — Storage misconfiguration shows up only as a bare 500 on save

- **Severity**: ⚠️ WARNING
- **Impact**: 🔎 MEDIUM — real tradeoff; pause to reason through it
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:44-59, src/Expify.Api/Receipts/ReceiptEndpoints.cs:181
- **Detail**: Startup checks only that a storage setting exists. In production, any of these surfaces on the first save rather than at startup:
  - a malformed `Storage__Photos__BlobServiceUri`;
  - a missing container;
  - a missing or lapsed role assignment.

  The save then throws `UriFormatException` or `RequestFailedException` (for example 403). There is no handler, so the user gets an empty 500 ("Something went wrong."), while `/api/health` and the deploy smoke test stay green. This consolidates Phase 1 F1.
- **Fix A ⭐ Recommended**: At startup, validate `BlobServiceUri` as an absolute https URI. On save, catch `RequestFailedException`, log it at Error and return 503 "We couldn't store the photo. Try again later."
  - Strength: A typo fails the deploy, and a storage outage gives a clear message, while startup still doesn't depend on Storage being reachable.
  - Tradeoff: A missing role still shows up only on the first save, though as a clear 503 with a log line.
  - Confidence: HIGH — small, mirrors the existing checks.
  - Blind spot: None significant.
- **Fix B**: Also probe the container at startup (`GetPropertiesAsync`), failing startup if the probe fails.
  - Strength: Catches a missing role or container at deploy time.
  - Tradeoff: A Storage outage or slow token fetch stops the app from starting. It would also add to cold starts, which already took about 110 s this deploy.
  - Confidence: MED.
  - Blind spot: How managed identity token fetching behaves during the warm-up probe.
- **Decision**: FIXED via Fix A.
  - Startup now rejects a `BlobServiceUri` that is not an absolute https URI (`Program.cs`).
  - A failed photo write on save logs at Error and returns 503 "We couldn't store the photo. Try again later." (`ReceiptEndpoints.cs`). The frontend shows that message through `apiErrorMessages`.
  - Tests: `Save_returns_503_with_a_plain_message_when_the_photo_cannot_be_stored`, and `A_blob_service_uri_that_is_not_absolute_https_stops_startup` with 2 cases. The break-check went red on all 3.

### F5 — Photo bytes aren't checked, and `nosniff` isn't set

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Receipts/ReceiptEndpoints.cs:275, 310-314
- **Detail**: The stored content type comes from the jpeg/png/webp allowlist, but the bytes themselves are never checked. For example, an HTML file declared as `image/png` is stored and served back from the app's origin as `image/png`. Only the owner can fetch it, and modern browsers won't render it as HTML, so it isn't realistically exploitable. No response sets `X-Content-Type-Options: nosniff`.
- **Fix**: Add `nosniff` to every response, which is a single middleware line. Optionally, check the leading bytes against the declared type.
- **Decision**: FIXED. A middleware in `Program.cs` now sets `X-Content-Type-Options: nosniff` on every response. The assertion was added to `Saved_receipt_reads_back_with_its_photo`, and the break-check went red. Byte checking was not added.

### F6 — A retried insert can delete the photo of a receipt that was saved

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Receipts/ReceiptEndpoints.cs:184-202, src/Expify.Api/Program.cs:64
- **Detail**: `EnableRetryOnFailure` retries `SaveChanges`. If the first commit succeeds but its reply is lost, the retry reinserts the same Guid and fails with a duplicate key. The catch block then deletes the photo of the receipt that was in fact saved, and the receipt page shows a broken photo. This is rare: it needs a transient failure at exactly commit time.
- **Fix**: In the catch block, delete the photo only if no receipt with that Id exists (or skip the delete on SQL errors 2601/2627).
- **Decision**: SKIPPED

### F7 — Photo resize has no fallback and holds the full-size image in memory

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Web/src/app/receipts/image-resize.ts:9-31
- **Detail**: If `createImageBitmap(file, { imageOrientation })` rejects, as on older iOS Safari or with a HEIC file on desktop, the user stays on the pick step with a message and can't continue. "Enter it yourself" is reachable only from the failed state, and saving needs a photo anyway. The canvas is also never released, and iOS has a total canvas memory limit. The phone check passed on your device.
- **Fix**: Add a fallback through an `<img>` element plus canvas, and set `canvas.width = canvas.height = 0` after `toBlob`.
- **Decision**: SKIPPED

### F8 — The deploy docs don't record the new Azure resources

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Scope Discipline
- **Location**: context/deployment/deploy-plan.md, README.md
- **Detail**: Neither the README nor `deploy-plan.md` records the Storage account, the `receipts` container, the Storage Blob Data Contributor role, or the three app settings. The README points to `deploy-plan.md` for setup. The `gpt` model alias exists only as an App Service setting, so anyone rebuilding the environment would miss these steps. The README also still says the first run creates "the Identity tables".
- **Fix**: Add a "Photo storage and extraction" section to `deploy-plan.md`, covering the resources, the role and the setting names but no values. Change "with the Identity tables" in the README to "with its tables".
- **Decision**: SKIPPED

### F9 — The Azure packages bring in .NET 10 extension libraries, and the csproj comment doesn't say so

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Expify.Api.csproj:11-12, 23-25
- **Detail**: Azure.Core pulls in 10.0.9 builds of the `Microsoft.Extensions.*` abstractions, which replace the ASP.NET Core 9 copies at runtime. This is supported and the target stays `net9.0`. The csproj comment explains only the System.Text.Json pin. This is Phase 1 F2.
- **Fix**: Extend the csproj comment to name the 10.x abstractions and say when the System.Text.Json pin can be removed.
- **Decision**: SKIPPED

### F10 — The local photo store has rough edges (Development and tests only)

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Storage/LocalFolderReceiptPhotoStore.cs:10, 29-50, 66-89
- **Detail**: This consolidates Phase 1 F3 and F4:
  - a failed write leaves a partial file;
  - a failed content-type file write leaves a photo that reads back as `application/octet-stream`;
  - a read that races with a delete throws `FileNotFoundException`, which surfaces as a 500;
  - `Resolve` accepts names ending in `.contenttype`.

  None of these can happen in production, which uses the Blob store, and photo names are always built on the server.
- **Fix**: In this store:
  - on a failed write, delete both the photo and its content-type file;
  - on read, return null when the file is not found;
  - reject names ending in `.contenttype`.
- **Decision**: FIXED in `LocalFolderReceiptPhotoStore.cs`:
  - A failed save now deletes the photo and its content-type file, but never an existing file that the save refused to overwrite.
  - A read that finds the file gone returns null.
  - `Resolve` refuses names ending in `.contenttype`, ignoring case.
  - Tests: `LocalFolderReceiptPhotoStoreTests` (6 tests). The break-check went red on 3 of them.

## Triage summary (2026-12-30)

- **Fixed:** F2, F3, F4 (Fix A), F5, F10
- **Skipped:** F1, F6, F7, F8, F9
- **After the fixes:** build has 0 warnings, `dotnet test` passes 70/70, and there are no vulnerable packages. The frontend was not changed.
