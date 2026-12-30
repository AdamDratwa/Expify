# Add First Receipt — Plan Brief

> Full plan: `context/changes/add-first-receipt/plan.md`

## What & Why

A signed-in user can photograph a receipt on their phone, check and correct what the AI read (store, date, items with categories, and the total), and save it with its photo. Only the owner can read it back. This is the roadmap's north star (S-02): the smallest slice that proves the product works, and the one that carries its riskiest assumption, that AI can read receipts fast and accurately enough.

## Starting Point

The F-01 spike left a working OpenRouter extractor (GPT-6.1 Sol), a prompt with a provisional 10-category list, and an anonymous Development-only endpoint. The extractor holds a photo in memory about 4 times. S-01 added sign-in, a fallback policy that gates every endpoint, a rate limiter and SQL Server through EF Core. There is no receipt table, no photo storage and no receipt UI yet.

## Desired End State

From the home page, the user taps "Add a receipt", picks a photo and waits about 15 s. They then review an editable form in which item rows can be added and removed, and a live difference line shows how far the item prices are from the total. Save stays disabled until the items add up exactly to the total, and the date, the total and at least one item are filled in.

If the AI fails, the user can try again, pick another photo, or enter the receipt by hand. A saved receipt opens a confirmation page with its photo. Another account gets 404. Photos live in a private Azure Blob container, and the PRD says 20 s.

## Key Decisions Made

| Decision | Choice | Why (1 sentence) |
| --- | --- | --- |
| Categories (roadmap Q6) | Fixed list of 10, one per item | S-03 grouping and S-04 limits need stable names, and the schema already enforces the list. |
| Flow | Extract (stores nothing), then save with the photo uploaded again | Nothing is stored before review, so there are no drafts or orphan photos to clean up. |
| Photo storage | Azure Blob through the managed identity; a local folder in Development | Matches infrastructure.md, uses no keys and costs under $1/month. |
| Totals vs items | Item prices must equal the total exactly before Save | S-03 category amounts always add up to the month total. |
| Required to save | Date, total and at least one item; store optional | Guarantees what S-03 and S-04 need without blocking on an unreadable shop name. |
| AI failure | Try again / choose another photo / enter it yourself | The user is never stuck when the AI fails or a receipt is faded. |
| Review editing | Edit, add and remove items | Needed to satisfy the total rule when the AI missed or invented a line. |
| Currency | PLN only; other currencies warned about and refused | S-03 can sum without exchange rates. |
| Latency target | Change the PRD and README to 20 s in this change | Closes the spike follow-up; the shipped feature is measured against what is documented. |
| Verification | Keep the Development-only endpoint and re-measure locally over 20 receipts | No harness changes; the production measurement is not done. |
| Testing | API integration tests only | Same as S-01; the form logic is checked by hand. |

## Scope

**In scope:**
- `Receipt`/`ReceiptItem` tables and an additive migration.
- `IReceiptPhotoStore`, with Blob and local-folder implementations.
- The production extractor, with its memory fix, a per-user rate limit and plain error messages.
- Save validation, including the sum rule.
- Owner-only GET for a receipt and its photo, and a categories endpoint.
- The Angular add-receipt flow: resize, reading state, review form, failure options and a confirmation page.
- The PRD and docs updates, the Azure Storage setup, and a local re-measure.

**Out of scope:**
- A receipt list, editing or deleting saved receipts.
- Monthly views and limits (S-03 and S-04).
- Changes to the category list.
- Other currencies.
- Measuring from production.
- Frontend unit tests.
- Server-side image processing and duplicate detection.
- Azurite.

## Architecture / Approach

The browser resizes the photo (≤ 2000 px, JPEG 85, EXIF orientation) and sends it to `POST /api/receipts/extract`. That endpoint calls the shared `IReceiptExtractor` and returns only the fields. After review, `POST /api/receipts` receives the photo plus the fields as JSON. It validates them, writes the photo to `IReceiptPhotoStore` as `<userId>/<id>.jpg`, inserts the receipt and its items, and deletes the photo again if the insert fails.

Reads filter by the caller's user id. All endpoints are gated by the existing fallback policy. The multipart endpoints disable antiforgery and rely on the `SameSite=Strict` cookie.

## Phases at a Glance

| Phase | What it delivers | Key risk |
| --- | --- | --- |
| 1. Receipt data model and photo storage | Tables, migration, photo store, and a startup check for storage configuration | The startup check stops production if pushed before the Azure setup |
| 2. Receipt API and integration tests | Extract, save and owner-only reads, the memory fix, and tests with a fake extractor | Error details leaking to the browser; the exact-decimal sum rule |
| 3. Angular add-receipt flow | Pick and resize, the reading state, the review form with item rows and the difference line, failure options, the confirmation page | Float rounding in the difference; phone layout and photo orientation |
| 4. Azure setup, docs and go-live | Storage account and role, app settings, the PRD at 20 s, docs, the local re-measure, a phone check | The re-measure falling below 18/20 or p95 above 20 s |

**Prerequisites:**
- S-01 and F-01 are done.
- The owner creates the Storage account, the container, the role and three app settings **before the first push of this change**.
- The OpenRouter key is in user secrets locally.

**Estimated effort:** about 3–4 sessions across 4 phases.

## Open Risks & Assumptions

- **Unproven in production:** the 90% and 20 s targets are measured only from the owner's machine. Latency from App Service in Poland Central stays unmeasured, as decided.
- **Not proven on large samples:** accuracy was only 2/2 in the spike. If the 20-receipt re-measure falls short, the provider decision is revisited before go-live.
- **The sum rule may slow review** when the AI misreads lines. Editable rows and the live difference line are meant to soften that.
- **HEIC uploads:** `createImageBitmap` decoding HEIC depends on the browser. iOS Safari normally hands over JPEG, but HEIC may fail on some Android browsers. The failure shows as a readable error, not data loss.

## Success Criteria (Summary)

- On a phone, the owner adds a real receipt, fixes a field until the totals match, saves it, and sees it with its photo on the live site.
- A second account cannot see that receipt or its photo. Nothing is stored for a receipt the user never saved.
- The local re-measure over 20 receipts shows at least 18 exact totals and p95 ≤ 20 s.
