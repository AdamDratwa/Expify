<!-- IMPL-REVIEW-REPORT -->
# Implementation Review: Add first receipt

- **Plan**: context/changes/add-first-receipt/plan.md
- **Scope**: Phase 1 of 4
- **Reviewed phases**: 1
- **Date**: 2026-12-23
- **Verdict**: APPROVED
- **Findings**: 0 critical, 2 warnings, 2 observations

## Verdicts

| Dimension | Verdict |
|-----------|---------|
| Plan Adherence | PASS |
| Scope Discipline | PASS |
| Safety & Quality | WARNING |
| Architecture | PASS |
| Pattern Consistency | PASS |
| Success Criteria | PASS |

Notes:
- Every planned item matches. The additions outside the plan are the reported adaptations: the explicit table names, the System.Text.Json pin and the test factory's photo folder. The roadmap status flip is expected.
- Checked and clean: path traversal in the local store, migration cascade paths, `DateOnly` and decimal mapping, secrets, stream ownership, and the credential lifetime.
- The missing-setting check runs before `Build()`, so production without the storage setting would not start.
- Success criteria: gates 1.1–1.5 were re-run this session and passed; 1.6 was confirmed by the user.
- Reminder, not a finding: per `plan.md:100`, do the Phase 4 Azure storage setup before pushing this change.

## Findings

### F1 — Startup checks only that a storage setting is present

- **Severity**: ⚠️ WARNING
- **Impact**: 🔎 MEDIUM — real tradeoff; pause to reason through it
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:44-57, src/Expify.Api/Storage/BlobReceiptPhotoStore.cs:20
- **Detail**: The store is a singleton and is built on first resolve, so these misconfigurations surface on the first upload rather than at startup:
  - a malformed `Storage__Photos__BlobServiceUri`, where `new Uri` throws;
  - a local folder that cannot be created;
  - a missing container or a missing Storage Blob Data Contributor role.

  In every case `/api/health` and the deploy smoke test still pass, and every save returns 500.
- **Fix A ⭐ Recommended**: Validate `BlobServiceUri` at startup: it must be an absolute https URI, otherwise throw with the setting name. Keep the container and role check as the manual first-upload check in Phase 4.
  - Strength: Catches the most likely typo at deploy time with a couple of lines, and startup does not depend on Storage being reachable.
  - Tradeoff: A missing role or container still shows up only on the first upload.
  - Confidence: HIGH — mirrors the existing fail-fast checks.
  - Blind spot: None significant.
- **Fix B**: Also resolve the store right after `Build()` and probe the container (`GetPropertiesAsync`), failing startup if that fails.
  - Strength: Also catches a missing role or container at deploy time, as the S-01 database failure would have needed.
  - Tradeoff: A Storage outage or slow token fetch stops the app from starting, and the probe needs a test-environment bypass.
  - Confidence: MED — the probe is simple; the effect on startup time and restarts is unmeasured.
  - Blind spot: How the managed identity token fetch behaves during an App Service cold start.
- **Decision**: SUPERSEDED — carried into reviews/impl-review.md (full review, 2026-12-30)

### F2 — Azure packages bring .NET 10 extension libraries into the net9.0 app

- **Severity**: ⚠️ WARNING
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Expify.Api.csproj:11-12, 23-25
- **Detail**: Azure.Core 1.60 pulls 10.0.9 builds of the `Microsoft.Extensions.*` abstractions (Options, Primitives, DI, Logging and Configuration abstractions, and others) and of `System.Diagnostics.DiagnosticSource`. These replace the ASP.NET Core 9 framework's copies at runtime. This is supported, since the packages have net9.0 builds, and the target is still `net9.0`. However, the csproj comment mentions only System.Text.Json, so the 9/10 mix is undocumented.
- **Fix**: Extend the csproj comment to say that Azure.Core brings in the 10.x `Microsoft.Extensions.*` abstractions, and that the System.Text.Json pin can go once Azure.Core references 10.0.16 or later.
- **Decision**: SUPERSEDED — carried into reviews/impl-review.md (full review, 2026-12-30)

### F3 — The local store can leave partial files, and a read can race with a delete

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Storage/LocalFolderReceiptPhotoStore.cs:29-34, 40, 50
- **Detail**: These affect Development and tests only; the Blob store commits each upload whole.
  - A failed or cancelled copy leaves a partial file.
  - A failed content-type file write leaves a photo that reads back as `application/octet-stream`.
  - A read checks that the file exists and then opens it, so a delete in between throws `FileNotFoundException` and the request fails with 500.
  - A duplicate save throws `IOException` here but `RequestFailedException` (409) in the Blob store.
- **Fix**: In `SaveAsync`, delete the photo and its content-type file when the write fails. In `OpenReadAsync`, catch `FileNotFoundException` and return null.
- **Decision**: SUPERSEDED — carried into reviews/impl-review.md (full review, 2026-12-30)

### F4 — The local store accepts names ending in `.contenttype`

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Storage/LocalFolderReceiptPhotoStore.cs:10, 66-89
- **Detail**: `Resolve` accepts a name such as `u/r.jpg.contenttype`, which would read or overwrite another photo's content-type file. This is not reachable, because Phase 2 builds every name on the server from the jpeg/png/webp allowlist. The store just shouldn't rely on the caller for it.
- **Fix**: Make `Resolve` reject names that end with the content-type suffix.
- **Decision**: SUPERSEDED — carried into reviews/impl-review.md (full review, 2026-12-30)
