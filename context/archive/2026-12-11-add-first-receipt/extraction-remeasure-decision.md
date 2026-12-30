# Extraction re-measure: decision

- **Date:** 2026-12-30
- **Report:** [extraction-remeasure.md](extraction-remeasure.md), produced by `tools/extraction-spike/run-spike.ps1 -Models gpt` against the local API (`http` profile).
- **Decision (owner):** accept and record the risk. Keep the PRD target ("extracted fields appear within 20 seconds") and go live with S-02.

## Result against the plan's acceptance rule

The plan (Phase 4, change 3) accepts at least 90% exact totals and p95 ≤ 20 s.

| Measure | Result | Target | Verdict |
| --- | --- | --- | --- |
| Exact totals | 12 / 13 (92%) | ≥ 90% | Met |
| Calls with a parsed result within 20 s | 10 / 13 (77%) | ≥ 95% (p95 ≤ 20 s) | **Not met** |
| Median latency | 11.5 s | — | — |
| Slowest calls | 20.1 s, 50.4 s, timeout at 60 s | — | — |

Notes:
- **The 10 s verdict is outdated.** The report's "Latency FAIL" uses the spike script's old 10 s rule. Against 20 s, the result is the one in the table above.
- **The sample is 13 receipts, not 20.** `truth.csv` has answers for only 13 of the 20 photos (none for paragon9 or paragon15–20), so the script measured 13. The plan's "≥ 18/20" is applied here as the same 90% ratio.
- **The slowness is on the provider side.** For each call, OpenRouter's own processing time (`ProviderMs`) is within about 0.6 s of the total, and every call was served by OpenAI.
- **Accuracy holds whenever a call returns.** The only wrong total is the call that timed out; every call that came back had the correct total.
- **This is the first real latency sample.** The spike chose 20 s from a dry run of 2 receipts.

## Accepted risk

- Most receipts read in about 3–20 s. Roughly 1 in 5 can take much longer, observed up to 50 s.
- A rare call may run until the server's 90 s timeout. The user then sees "We couldn't read this receipt." and can "Try again" or "Enter it yourself". Nothing is saved without review, so no data is at risk, only waiting time.

## Follow-ups (not in this change)

- Add `truth.csv` rows for paragon9 and paragon15–20, so the next measurement covers all 20 photos.
- Update `run-spike.ps1` so its latency rule uses 20 s instead of the spike's 10 s.
- If slow calls persist in real use, consider:
  - a shorter server timeout with one automatic retry;
  - a faster model alias;
  - a smaller upload size.
