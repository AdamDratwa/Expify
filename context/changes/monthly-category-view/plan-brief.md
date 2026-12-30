# Monthly Category View — Plan Brief

> Full plan: `context/changes/monthly-category-view/plan.md`

## What & Why

Roadmap slice S-03: the user can see where their money went this month. The signed-in home page shows the month's spending as a bar chart grouped by category, the amount per category and the month's total, with previous/next month switching. This closes the PRD's primary loop (upload → review → save → see the month by category) and covers FR-005, FR-006 and FR-007.

## Starting Point

S-02 saves reviewed receipts with a purchase date, a total and items, each item in one of 10 fixed categories (prices may be negative for discount lines and always add up to the total). An index on `(UserId, PurchaseDate)` exists for this view. The home page only has "Add a receipt" and "Sign out", and there is no chart library.

## Desired End State

Opening the app shows the current month, for example "December 2026 · 49.00 PLN · 2 receipts", with category rows such as groceries 40.00, dining 12.00, other −3.00, each with a bar. Previous/next switch months (the month is in the URL, "next" stops at the current month), an empty month says so, and a saved receipt's page links to its month. Another account never sees these sums.

## Key Decisions Made

| Decision | Choice | Why (1 sentence) |
| --- | --- | --- |
| Which date sets the month | Purchase date | It matches when the money was spent and S-04's calendar-month limits, and uses the existing index. |
| Month switching | Previous/next, month in the URL, no going past the current month | It meets the "several months" success criterion without FR-008's comparison. |
| Chart | Hand-made horizontal bars in HTML/CSS | No dependency, tiny bundle, readable on a phone and as a plain list. |
| Placement | The home page is the view | The upload → save → see loop ends where the app opens. |
| Category rows | Only non-zero sums, largest first, ties in fixed order; negatives shown with an empty bar | A short list with the biggest spend on top, and the rows always add up to the total. |
| Testing | API integration tests only | Same as S-01 and S-02; aggregation and isolation are what can go wrong. |
| Default month | The browser's local date, not UTC | At 00:30 on 1 January in Poland the user expects January. |
| Where the rules live | The server filters and sorts the rows | The decided rules are covered by the API tests. |

## Scope

**In scope:**
- `GET /api/receipts/monthly-summary?month=yyyy-MM` (owner-scoped, requires sign-in) with integration tests
- The month view on `/`: total, receipt count, category bars, previous/next, loading, empty and error states, phone layout
- A "See <month>" link on the receipt page
- README and AGENTS.md status updates

**Out of scope:**
- Month comparison (FR-008), a receipt list, editing or deleting receipts, category limits (S-04)
- A month dropdown, a chart library, donut/pie, tooltips
- Grouping by saved date, hiding negative categories, currencies other than PLN
- Frontend component specs, schema changes, new settings

## Architecture / Approach

The client sends the month (from the URL or the local date). The server runs two indexed queries filtered by the caller and the half-open purchase-date range: receipt totals and count, and item prices summed per category. It then drops zero rows, sorts them and returns them. The client formats amounts and sizes each bar against the largest positive category. Home reloads on every visit, so a new receipt shows right away.

## Phases at a Glance

| Phase | What it delivers | Key risk |
| --- | --- | --- |
| 1. Monthly summary API | Summary endpoint plus integration tests (sums, order, boundaries, isolation, invalid month) | Off-by-one at month boundaries; a missing owner filter |
| 2. Month view on home and go-live | Bar-chart month view on `/`, prev/next, receipt-to-month link, docs, production check | Layout on a narrow phone screen; UTC instead of local month |

**Prerequisites:** S-02 archived (done); receipts saved locally to check against.
**Estimated effort:** ~1–2 sessions across 2 phases.

## Open Risks & Assumptions

- A negative category row (a discount line tagged on its own) may look odd; accepted so the rows always add up to the total.
- Assumes the user's browser clock and time zone are right for the default month.
- The production check needs the user's push, so it is recorded in the epilogue.

## Success Criteria (Summary)

- A signed-in user saves a receipt and sees that month's spending grouped by category, with the total, on a phone browser.
- Receipts from several months each appear in their own month as the user steps through months.
- No account sees another account's sums.
