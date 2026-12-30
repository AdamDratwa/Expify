# Monthly Category View Implementation Plan

## Overview

Roadmap slice S-03. The signed-in home page becomes a monthly view: the month's spending as a bar chart grouped by category, the amount per category, and the month's total, with previous/next month switching. One new owner-scoped endpoint, `GET /api/receipts/monthly-summary?month=yyyy-MM`, does the aggregation. It covers FR-005, FR-006 and FR-007, and the PRD Primary and Secondary success criteria (see that month's spending grouped by category, across several months).

## Current State Analysis

- Receipts are saved by S-02 (`add-first-receipt`, archived). A `Receipt` has `UserId`, `PurchaseDate` (`date`), `CreatedAt`, `Currency` (always `PLN`), `Total` (`decimal(10,2)`) and `Items`. A `ReceiptItem` has `Price` (`decimal(10,2)`, may be negative for a printed discount line) and `Category`, one of the 10 fixed values in `ExtractionPrompt.Categories`.
- The save validator requires at least one item and requires the item prices to add up exactly to the total, so the sum of all item prices in a month equals the sum of the receipt totals.
- There is no read over many receipts yet: the only reads are `GET /api/receipts/{id}` and its photo, both filtered by owner in the query.
- The home page (`/`) shows only the signed-in email, "Add a receipt" and "Sign out". After a save, the app navigates to `/receipts/:id`, whose page has "Add another receipt" and "Home" links.
- The frontend has no chart library. `npm run build` fails above 1 MB initial bundle or 8 kB per component style; shared styles go in `src/styles.scss`. Client money is integer grosz (`receipts/money.ts`).

## Desired End State

A signed-in user opens the app and sees the current month (by their browser's local date), for example "December 2026": the total ("49.00 PLN"), the number of receipts, and one row per category with spending, largest first, each with a horizontal bar and its amount. Previous/next buttons switch months, the month is in the URL (`/?month=2026-11`), and "next" is disabled on the current month. An empty month says so. After saving a receipt, its page links to the month of its purchase date, which shows the new receipt counted. Another account never sees these sums.

Verify by: API integration tests for the summary endpoint; a manual check on a phone-width browser locally; and a production check after the push.

### Key Discoveries:

- The `(UserId, PurchaseDate)` index was added for this view: `src/Expify.Api/Data/AppDbContext.cs:34`. No migration is needed.
- `Receipt.cs:5-6` already describes the intended query: by `UserId` and `PurchaseDate`, summing `Total` or the items' `Price` by `Category`.
- Owner filtering in the query itself, 404 not 403, and the endpoint group's `RequireAuthorization()`: `src/Expify.Api/Receipts/ReceiptEndpoints.cs:41`, `:225-243`.
- Fixed category order: `src/Expify.Api/Extraction/ExtractionPrompt.cs:19-31`.
- Negative item prices are legal (`ReceiptItem.cs:3-4`; test `A_negative_discount_line_that_balances_saves` in `tests/Expify.Api.Tests/ReceiptApiTests.cs:287`).
- The signed-out theory `Signed_out_calls_return_401` (`ReceiptApiTests.cs:28`) lists every receipt path; the new path joins it.
- The add-receipt page navigates to the saved receipt: `src/Expify.Web/src/app/pages/add-receipt/add-receipt.ts:220`.

## What We're NOT Doing

- No month-to-month comparison or progress (FR-008, parked in the PRD).
- No list of the month's receipts, and no editing or deleting receipts (parked in the roadmap).
- No category limits or over-limit warnings (S-04).
- No month dropdown or list of months that have data; switching is previous/next only.
- No chart library, no donut/pie, no hover tooltips or animation.
- No grouping by saved date (`CreatedAt`); the month is the purchase date's month.
- No hiding of negative categories; no showing of categories with a zero sum.
- No currencies other than PLN.
- No frontend component specs; the page is checked by hand.
- No schema change, migration, or new App Service setting.

## Implementation Approach

The server does the aggregation, the zero-row filtering and the ordering, so the rules the user decided are covered by the API integration tests. The client only formats the response, picks the default month from the local date, and sizes the bars. The home page reloads the summary on every visit, so a saved receipt shows as soon as the user returns to it; the receipt page links to the receipt's own month so a back-dated receipt lands in the right place.

## Critical Implementation Details

- **Default month comes from the browser's local date, not UTC.** The user is in Poland: at 00:30 on 1 January local time, UTC is still 31 December. The client always sends `month`; the server never infers "current month" itself.
- **Month range is half-open:** `PurchaseDate >= first day of month && PurchaseDate < first day of next month`, so it uses the index and needs no "last day" arithmetic. Restrict the accepted year to 2000–2099 so that computing "next month" can never overflow (`9999-12`).

## Phase 1: Monthly summary API

### Overview

Add the owner-scoped summary endpoint and its integration tests.

### Changes Required:

#### 1. Response contract

**File**: `src/Expify.Api/Receipts/ReceiptContracts.cs`

**Intent**: Add the response shape of the monthly summary, documented like the existing records.

**Contract**: `MonthlySummaryResponse(string Month, string Currency, decimal Total, int ReceiptCount, IReadOnlyList<CategoryAmount> Categories)` and `CategoryAmount(string Category, decimal Amount)`. Serialized camelCase: `{ "month": "2026-12", "currency": "PLN", "total": 49.00, "receiptCount": 2, "categories": [{ "category": "groceries", "amount": 40.00 }, …] }`.

#### 2. Summary endpoint

**File**: `src/Expify.Api/Receipts/ReceiptEndpoints.cs`

**Intent**: Map `GET /monthly-summary` in the existing `/api/receipts` group (so it requires sign-in like the rest), returning the caller's spending for one calendar month of purchase date.

**Contract**:
- Route `GET /api/receipts/monthly-summary?month=yyyy-MM`, name `GetMonthlySummary`. It does not collide with `/{id:guid}`.
- `month` is required and must be exactly `yyyy-MM` with year 2000–2099 and month 01–12; otherwise 400 as a validation problem on `month` with a plain message (for example "Use a month in the form yyyy-MM.").
- Both queries filter by the caller's user id and the half-open purchase-date range, in the query itself, with `AsNoTracking`.
- `Total` = sum of the receipts' `Total`; `ReceiptCount` = number of receipts; `Categories` = item `Price` summed per `Category` across those receipts.
- Drop categories whose sum is exactly 0. Order by amount descending, ties by position in `ExtractionPrompt.Categories`. Negative sums stay in the list (they sort last).
- An empty month (or one with no receipts for this user) returns 200 with `total` 0, `receiptCount` 0 and an empty `categories`.
- `Currency` is `"PLN"`.

#### 3. Integration tests

**File**: `tests/Expify.Api.Tests/MonthlySummaryApiTests.cs` (new), plus `tests/Expify.Api.Tests/ReceiptApiTests.cs`

**Intent**: Cover the aggregation and isolation against real SQL Server, through the public API (save receipts, then read the summary).

**Contract**: Tests, each saving receipts through `POST /api/receipts` with dates in the past:
- Sums per category and the total over several receipts, ordered by amount descending; the receipt count.
- The worked example: groceries 40.00, dining 12.00 and a discount line `other` −3.00 → rows `groceries 40.00, dining 12.00, other -3.00`, total 49.00.
- Tie order: two categories with the same sum appear in fixed-list order.
- A category whose items cancel to 0 is not listed.
- Month boundaries: receipts dated the last day of the previous month and the first day of the next month are excluded; the first and last day of the month are included.
- Owner isolation: another account's receipts in the same month are not counted.
- Empty month: 200 with zero total, zero count, empty categories.
- Invalid `month` (missing, `2026-13`, `2026-1`, `abc`, `1999-12`) → 400 with an error on `month`.
- Add `GET /api/receipts/monthly-summary?month=2026-12` to the `Signed_out_calls_return_401` theory.

If the save and sign-in helpers are needed in both test classes, move them from `ReceiptApiTests` into a small shared internal static helper; do not change what existing tests assert.

### Success Criteria:

#### Automated Verification:

- The solution builds with no warnings: `dotnet build Expify.sln`
- All API tests pass, including the new summary tests: `dotnet test Expify.sln`

#### Manual Verification:

- With the API running locally (http profile) and signed in through the frontend, opening `/api/receipts/monthly-summary?month=<a month with saved receipts>` in the browser shows sums that match those receipts

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human that the manual testing was successful before proceeding to the next phase.

---

## Phase 2: Month view on home and go-live

### Overview

Turn the home page into the monthly view, link each saved receipt to its month, update the docs, and check production after the push.

### Changes Required:

#### 1. Client contract and service call

**Files**: `src/Expify.Web/src/app/receipts/receipt.ts`, `src/Expify.Web/src/app/receipts/receipts.service.ts`

**Intent**: Type the summary response and fetch it.

**Contract**: `MonthlySummary { month: string; currency: string; total: number; receiptCount: number; categories: { category: string; amount: number }[] }`; `ReceiptsService.monthlySummary(month: string): Promise<MonthlySummary>` calling `/api/receipts/monthly-summary?month=<month>` (send the value as an HTTP param, not by string concatenation).

#### 2. Month helpers

**File**: `src/Expify.Web/src/app/receipts/month.ts` (new)

**Intent**: Small pure helpers so the page stays simple: the current month from the local date, validation of a `yyyy-MM` string from the URL, previous/next month, and a label such as "December 2026" (English, `Intl.DateTimeFormat`).

**Contract**: Months are `yyyy-MM` strings. The current month uses the local date (`new Date()` local getters), never `toISOString()`. Comparing two `yyyy-MM` strings as text gives their order.

#### 3. Home page as the month view

**Files**: `src/Expify.Web/src/app/pages/home/home.ts`, `src/Expify.Web/src/app/pages/home/home.html`

**Intent**: Show the selected month's summary on the signed-in home page, keeping "Add a receipt" and "Sign out".

**Contract**:
- The month comes from the `month` query parameter when it is a valid `yyyy-MM`, otherwise the current local month. Reload the summary whenever the query parameter changes.
- Previous/next buttons navigate to `/?month=<month>`. "Next" is disabled when the shown month is the current month or later.
- Show: the month label as a heading, the total via `formatAmount` ("49.00 PLN"), the receipt count ("2 receipts" / "1 receipt"), then one row per category in the order the API returns: category name, a bar, the amount.
- Bar width: amount ÷ the largest positive amount in the month, as a percentage; a negative amount gets an empty bar. The bar is decorative (`aria-hidden`); the name and amount are text in a list, so the data reads without the chart.
- States: loading ("Loading…", `aria-live`), error (messages via the existing `apiErrorMessages`, with prev/next still usable), empty month ("No receipts in December 2026." plus the "Add a receipt" link).

#### 4. Shared styles

**File**: `src/Expify.Web/src/styles.scss`

**Intent**: Styles for the month header with prev/next, the summary line and the category rows with bars, readable on a phone-width screen (rows wrap rather than overflow; amounts stay right-aligned). Put them in the shared stylesheet, like the existing page styles, to stay under the 8 kB component style budget.

**Contract**: New classes only; existing classes keep their look.

#### 5. Link from a saved receipt to its month

**Files**: `src/Expify.Web/src/app/pages/receipt/receipt.html`, `src/Expify.Web/src/app/pages/receipt/receipt.ts`

**Intent**: After a save (and on any receipt page), let the user go straight to the month the receipt counts in, so a back-dated receipt shows in the right month.

**Contract**: Replace the "Home" link on a loaded receipt with a link to `/` with `month` = the first 7 characters of `purchaseDate`, labelled with that month (for example "See December 2026"). The not-found and error states keep their "Home" link.

#### 6. Docs

**Files**: `README.md`, `AGENTS.md`

**Intent**: Record that the monthly view is built and category limits are not.

**Contract**: README status line and AGENTS.md opening paragraph: the monthly breakdown by category is built; category limits are not yet. AGENTS.md Project Structure: `Receipts/` also holds the monthly summary endpoint. No other rule changes (no new anonymous endpoint, no new setting).

### Success Criteria:

#### Automated Verification:

- The frontend builds within its budgets: `npm run build` in `src/Expify.Web`
- Frontend tests pass: `npx ng test --watch=false` in `src/Expify.Web`
- Frontend formatting is clean: `npx prettier --check .` in `src/Expify.Web`
- API tests still pass: `dotnet test Expify.sln`

#### Manual Verification:

- Locally, on a phone-width browser window, home shows the current month with the total, the receipt count and one bar row per category, largest first, and nothing overflows horizontally
- Previous/next switch months and update the URL; "next" is disabled on the current month; a month with no receipts shows the empty message
- Saving a new receipt and following "See <month>" shows it counted in that month's total and category rows, including for a receipt dated in a previous month
- A second account sees only its own monthly totals
- After the push, the production site shows the month view for a signed-in account and `/api/health` returns 200

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human that the manual testing was successful. The production check needs the user's push, so it is confirmed after the phase commit and recorded in the epilogue.

---

## Testing Strategy

### Unit Tests:

- None added (decision: API integration tests only).

### Integration Tests:

- `MonthlySummaryApiTests`: per-category sums and total, order and ties, zero-sum category dropped, negative discount category kept, month boundaries, owner isolation, empty month, invalid month → 400.
- `Signed_out_calls_return_401` covers the new path.

### Manual Testing Steps:

1. Run the API with the `http` profile and the frontend with `npm start`; sign in.
2. Narrow the browser to phone width; check the current month's chart, total and count.
3. Step back and forward through months; confirm the URL and the disabled "next".
4. Add a receipt dated last month; follow "See <month>" and confirm it is counted there.
5. Sign in as a second account and confirm its view does not include the first account's receipts.
6. After the push, repeat step 2 on `https://expify-adr.azurewebsites.net`.

## Performance Considerations

Two indexed queries per request (totals over receipts, sums over their items grouped by category), at most 10 category rows. Single-user scale; no caching.

## Migration Notes

None. No schema change; the existing `(UserId, PurchaseDate)` index serves the range filter.

## References

- Roadmap slice: `context/foundation/roadmap.md` (S-03)
- PRD: `context/foundation/prd.md` (FR-005, FR-006, FR-007, Success Criteria)
- Previous slice: `context/archive/2026-12-11-add-first-receipt/plan.md`
- Owner-filtered read pattern: `src/Expify.Api/Receipts/ReceiptEndpoints.cs:225`
- Test patterns: `tests/Expify.Api.Tests/ReceiptApiTests.cs`

## Progress

> Convention: `- [ ]` pending, `- [x]` done. Append ` — <commit sha>` when a step lands. Do not rename step titles. See `references/progress-format.md`.

### Phase 1: Monthly summary API

#### Automated

- [x] 1.1 The solution builds with no warnings: `dotnet build Expify.sln` — 61faee4
- [x] 1.2 All API tests pass, including the new summary tests: `dotnet test Expify.sln` — 61faee4

#### Manual

- [x] 1.3 With the API running locally (http profile) and signed in through the frontend, opening `/api/receipts/monthly-summary?month=<a month with saved receipts>` in the browser shows sums that match those receipts — 61faee4

### Phase 2: Month view on home and go-live

#### Automated

- [x] 2.1 The frontend builds within its budgets: `npm run build` in `src/Expify.Web`
- [x] 2.2 Frontend tests pass: `npx ng test --watch=false` in `src/Expify.Web`
- [x] 2.3 Frontend formatting is clean: `npx prettier --check .` in `src/Expify.Web`
- [x] 2.4 API tests still pass: `dotnet test Expify.sln`

#### Manual

- [x] 2.5 Locally, on a phone-width browser window, home shows the current month with the total, the receipt count and one bar row per category, largest first, and nothing overflows horizontally
- [x] 2.6 Previous/next switch months and update the URL; "next" is disabled on the current month; a month with no receipts shows the empty message
- [x] 2.7 Saving a new receipt and following "See <month>" shows it counted in that month's total and category rows, including for a receipt dated in a previous month
- [x] 2.8 A second account sees only its own monthly totals
- [ ] 2.9 After the push, the production site shows the month view for a signed-in account and `/api/health` returns 200
