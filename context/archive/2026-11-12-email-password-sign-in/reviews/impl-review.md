<!-- IMPL-REVIEW-REPORT -->
# Implementation Review: Email and password sign-in

- **Plan**: context/changes/email-password-sign-in/plan.md
- **Scope**: Full plan
- **Reviewed phases**: 1, 2, 3, 4
- **Date**: 2026-12-10
- **Verdict**: NEEDS ATTENTION
- **Findings**: 0 critical, 4 warnings, 6 observations

## Verdicts

| Dimension | Verdict |
|-----------|---------|
| Plan Adherence | WARNING |
| Scope Discipline | WARNING |
| Safety & Quality | WARNING |
| Architecture | PASS |
| Pattern Consistency | PASS |
| Success Criteria | PASS |

## Notes

- **Success criteria re-run on 2026-12-10:**
  - API tests: 12/12 pass.
  - Frontend tests: 2/2 pass.
  - `npm run build`: passes, initial bundle 251 kB.
  - Prettier: clean.
  - Vulnerable packages: none.
  - Docs grep: matches in both files.
  - `dotnet-ef`: 9.0.23.
  - Live site: `/api/health` returns 200 and a signed-out `/api/auth/me` returns 401.
  - `dotnet build` and `has-pending-model-changes` could not run, because the user's local API process locked `Expify.Api.exe`. Both passed at the phase gates and the code has not changed since. The tests ran against that build.
- **Disclosed adaptations:** all seven are present as described:
  - OpenAPI is anonymous in Development.
  - Auth middleware runs after static files.
  - Tests run in the "Testing" environment.
  - `api-error.ts` helper.
  - `clearUser()`.
  - Lazy routes.
  - Prettier `endOfLine`.
- **Undisclosed minor drifts accepted without a finding:**
  - The missing-connection-string check also fails in Development. This is stricter than the plan and harmless.
  - AGENTS.md gained a commit-convention section.
  - AGENTS.md gained a "never commit a production connection string" rule.
- **Nothing in "What We're NOT Doing" was violated.**

## Findings

### F1 — No SQL retry policy for Azure SQL

- **Severity**: ⚠️ WARNING
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:37
- **Detail**: `UseSqlServer(connectionString)` has no `EnableRetryOnFailure()`, and `Database.Migrate()` runs before the app starts listening.
  - A free-offer Azure SQL database that is resuming returns error 40613, and short failovers happen too.
  - At startup, the migration throws and the process crash-loops until the database is reachable.
  - Later, any Identity query that hits a transient fault returns a 500.
- **Fix**: `options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure())`. Identity opens no explicit transactions, so the retry strategy is safe.
- **Decision**: FIXED

### F2 — Test cleanup deletes whatever database the app resolved

- **Severity**: ⚠️ WARNING
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: tests/Expify.Api.Tests/ExpifyApiFactory.cs:54-59
- **Detail**: `DisposeAsync` calls `EnsureDeletedAsync()` on the app's `AppDbContext` without checking that it points at the throwaway `Expify_Test_<guid>` database.
  - The name check in `Register_creates_the_account_and_signs_in` runs inside one test only.
  - It is not verified that `UseSetting` overrides a `ConnectionStrings__Expify` environment variable.
  - If it doesn't, a test run deletes the real database.
- **Fix**: before deleting, assert that `GetDbConnection().Database == DatabaseName` and that it starts with `Expify_Test_`. Otherwise throw.
- **Decision**: SKIPPED

### F3 — Some valid email addresses cannot register

- **Severity**: ⚠️ WARNING
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:41-57, src/Expify.Api/Auth/AuthEndpoints.cs:53-66
- **Detail**: The username is the email, and Identity's default `AllowedUserNameCharacters` allows only letters, digits and `-._@+`. An address such as `o'brien@example.com` passes the email check, then fails with `InvalidUserName`, and the user sees a "Username … invalid" message under the email field.
- **Fix**: set `options.User.AllowedUserNameCharacters = string.Empty` in `AddIdentityCore`. That disables the character check; the email check and uniqueness still apply.
- **Decision**: FIXED

### F4 — `loadMe()` never caches the signed-out state, and its comment says otherwise

- **Severity**: ⚠️ WARNING
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Plan Adherence
- **Location**: src/Expify.Web/src/app/auth/auth.service.ts:23-28
- **Detail**: The plan says `loadMe()` calls `/me` once and caches the result, with a 401 meaning signed out. The error handler sets `meRequest = null` on every error, 401 included. So every guarded navigation while signed out (sign-in, then register, then sign-in) calls `/me` again. The comment says only non-401 failures skip the cache.
- **Fix**: in the error handler, reset `meRequest` only when the error is not an `HttpErrorResponse` with status 401.
- **Decision**: FIXED

### F5 — A failed logout request becomes an unhandled rejection

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Web/src/app/auth/auth.service.ts:47-54, src/Expify.Web/src/app/pages/home/home.ts:14-21
- **Detail**: `logout()` rethrows after its `finally`, and `Home.signOut` has no `catch`. On a network error, the user is cleared and redirected, but the error reaches the global handler.
- **Fix**: in `logout()`, catch the POST error and ignore it, because local state is cleared either way.
- **Decision**: SKIPPED

### F6 — No rate limiting on the auth endpoints

- **Severity**: 💡 OBSERVATION
- **Impact**: 🔎 MEDIUM — real tradeoff; pause to reason through it
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:50-52, src/Expify.Api/Auth/AuthEndpoints.cs:83-87
- **Detail**: Nothing throttles requests to the auth endpoints:
  - Lockout counts failures per account, so anyone who knows an email can keep that account locked by sending 5 wrong passwords every 15 minutes.
  - Trying passwords across many accounts and mass registration are not throttled.
  - Login for an unknown email skips password hashing, so it answers faster than a wrong password. That timing difference can reveal which emails have accounts.
  - Register's 409 also reveals which emails exist, which the plan accepted.
- **Fix A ⭐ Recommended**: Accept for the MVP and queue a follow-up for `AddRateLimiter` on `/api/auth/*`.
  - Strength: For a single-user personal app, the realistic risk is low, and the plan deliberately kept the scope minimal.
  - Tradeoff: The lockout-abuse and enumeration paths stay open until the follow-up lands.
  - Confidence: MEDIUM. The risk is low while the user base is one person.
  - Blind spot: How exposed the public URL is to bots.
- **Fix B**: Add a fixed-window rate limiter (per IP) on `/api/auth/*` now.
  - Strength: Closes brute force and slows enumeration immediately.
  - Tradeoff: New middleware plus tests. It depends on the forwarded client IP, and App Service can spread clients over shared addresses.
  - Confidence: MEDIUM. It is standard ASP.NET Core 9 middleware, but the limits are a guess.
  - Blind spot: The right limits, and how CI tests would interact with the limiter.
- **Decision**: FIXED via Fix B. Register and login share a fixed-window limit per client IP: `Auth:RateLimitPerMinute`, default 10, read per request. Over the limit they return 429 "Too many requests. Try again in a minute.". The test factory raises the limit to 1000, and the new test `Register_and_login_are_rate_limited_per_client` checks a limit of 3. Still open: the targeted lockout (5 attempts per 15 minutes stays under the limit) and the unknown-email timing difference.

### F7 — Logout doesn't invalidate a copied cookie

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Auth/AuthEndpoints.cs:102-106
- **Detail**: `SignOutAsync` only tells the browser to delete the cookie. A stolen copy of the cookie stays valid for up to 14 days with sliding expiration. The `Logout_ends_the_session` test only proves the client's cookie jar was cleared.
- **Fix**: call `userManager.UpdateSecurityStampAsync(user)` on logout. Identity's security-stamp validator rejects old cookies within 30 minutes by default; this is unverified for this exact setup, so add a test.
- **Decision**: SKIPPED

### F8 — No HSTS in production (pre-existing)

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Program.cs:125
- **Detail**: `UseHsts()` is never called. This predates the change: the scaffold had `UseHttpsRedirection` only. Because the session cookie is `Secure`, HSTS would stop a first plain-HTTP visit from being intercepted.
- **Fix**: add `app.UseHsts()` outside Development.
- **Decision**: SKIPPED

### F9 — The anonymous-endpoint lists in the docs are incomplete

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Plan Adherence
- **Location**: AGENTS.md (Hard rules, `AllowAnonymous` bullet), README.md ("Run the API")
- **Detail**: AGENTS.md leaves out the Development-only extraction and OpenAPI endpoints. README says "health, register and login are" anonymous and leaves out the `/api` 404 fallback, the SPA fallback and the Development-only endpoints.
- **Fix**: complete both lists.
- **Decision**: FIXED. Both lists are complete and also mention the register/login rate limit from F6.

### F10 — Two simultaneous registrations with the same email return 500, not 409

- **Severity**: 💡 OBSERVATION
- **Impact**: 🏃 LOW — quick decision; fix is obvious and narrowly scoped
- **Dimension**: Safety & Quality
- **Location**: src/Expify.Api/Auth/AuthEndpoints.cs:54-66
- **Detail**: Uniqueness is checked in code first. The unique `UserNameIndex` (username = email) still blocks the duplicate, but the request that loses the race throws `DbUpdateException`, which returns a 500. No duplicate account is created.
- **Fix**: accept as a rare race. Alternatively, catch `DbUpdateException` around `CreateAsync` and return the 409.
- **Decision**: FIXED. A `DbUpdateException` whose inner exception is a `SqlException` with number 2601 or 2627 (a unique-index violation) now returns the 409 duplicate-email message. Other database errors still surface.
