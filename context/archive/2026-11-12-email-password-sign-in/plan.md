# Email and Password Sign-In Implementation Plan

## Overview

Add accounts to Expify (roadmap S-01, PRD FR-001 and Access Control). A visitor can create an account with an email and password, sign in, stay signed in on their phone, and sign out. Every `/api` call and every app page made while signed out is refused. This is also the first slice with persistent data, so it brings in EF Core with SQL Server: LocalDB locally and Azure SQL in production. Each receipt in S-02 can then belong to an owner from its first save.

## Current State Analysis

- **API:** `src/Expify.Api/Program.cs` is a minimal API with no authentication, no data layer and no services beyond the Development-only extraction spike. Mapped routes:
  - `/api/health` (`Program.cs:52`)
  - a Development-only `POST /api/dev/receipts/extract` (`Program.cs:57-64`)
  - an `/api/{**rest}` 404 fallback (`Program.cs:67`)
  - the SPA fallback `MapFallbackToFile("index.html")` (`Program.cs:70`)
- **Forwarded headers:** `UseForwardedHeaders` is already configured (`Program.cs:35`), which `Secure` cookies behind App Service need (infrastructure.md, Unknown Unknowns).
- **No database yet:** infrastructure.md plans Azure SQL (free offer) in `rg-expify`, Poland Central. The deploy plan defers it "with the feature that needs them" (`context/deployment/deploy-plan.md:9`).
- **Local tools:** SQL Server LocalDB (`MSSQLLocalDB`) and a global `dotnet-ef` 10.0.13 are installed.
- **CI:** `.github/workflows/deploy.yml` has no database or `dotnet test` step. The build job runs on `ubuntu-latest`, which has no LocalDB. The deploy job's smoke test calls `/api/health` (`deploy.yml:89`), so the app must start successfully in production after every push.
- **Frontend:** `src/Expify.Web` is the untouched Angular 22 starter.
  - **Wiring:** routes are empty, and `provideHttpClient(withFetch())` is set (`app.config.ts:10`).
  - **Missing pieces:** no components, guards, interceptors or UI library.
  - **Placeholder:** `app.html` is the CLI placeholder, and `app.spec.ts:22` asserts its "Hello, expify-web" heading.
  - **Available:** `@angular/forms` is installed.
  - **Budgets:** a production build fails if any component style is over 8 kB.
- **Tests:** the API has no test project. `ng test` runs in CI.

## Desired End State

- A visitor opening the site while signed out is sent to `/sign-in`. From there they can switch to `/register`, create an account (email plus a password of at least 10 characters), and land on a gated home page. That page shows "Signed in as <email>" and a Sign out button.
- The sign-in lasts 14 days, renewed on use. Five wrong passwords lock the account for 15 minutes.
- Every `/api` endpoint requires a signed-in user unless it is explicitly anonymous. A signed-out call gets `401`, never a redirect. The anonymous ones are:
  - `/api/health`
  - register
  - login
  - the `/api` 404 fallback
  - the Development-only extraction endpoint
- Accounts and their password hashes live in SQL Server through ASP.NET Core Identity: LocalDB in Development, Azure SQL in production. Migrations apply automatically when the app starts.
- An xUnit integration test project covers the auth API and runs in CI against a SQL Server container.

Verify on the live site: register, sign out, sign in again; a signed-out `GET /api/auth/me` returns 401; and `/api/health` still passes the deploy smoke test.

### Key Discoveries:

- New endpoints must be mapped before the `/api/{**rest}` fallback (`Program.cs:67`). That fallback and the SPA fallback (`Program.cs:70`) are endpoints too, so a fallback authorization policy would gate them unless they are marked anonymous.
- **Static files:** `UseStaticFiles` (`Program.cs:50`) runs before routing and authorization, so the SPA's own JS and CSS stay public. That is intended: the SPA shell is public and the data behind `/api` is not.
- **Login redirects:** on .NET 9, Identity's application cookie redirects unauthenticated requests to `/Account/Login` by default. For API calls it must return 401 and 403 instead.
- **Dev proxy:** `proxy.conf.json` forwards `/api` to `http://localhost:5066` without rewriting, so in development the cookie is set on the `localhost:4200` origin. That is the single-origin assumption AGENTS.md relies on.
- **Dev extraction endpoint:** `tools/extraction-spike/run-spike.ps1` calls `/api/dev/receipts/extract` without a cookie, so gating that endpoint would break the archived spike tool.

## What We're NOT Doing

- **Account recovery and verification:** no password reset, email confirmation, change of email or password, or account deletion. There is no email sender yet.
- **Other sign-in methods and roles:** no external or social sign-in, no two-factor authentication, no roles. The PRD specifies one flat account type.
- **Invite gating:** registration is open to anyone with the URL.
- **"Remember me" choice:** every sign-in uses the same 14-day sliding cookie.
- **Antiforgery tokens:** CSRF is handled by a `SameSite=Strict` cookie, a single origin and JSON-only auth endpoints.
- **Receipt ownership:** no receipts or owned data yet. S-02 adds the first owner-scoped table.
- **Frontend tests:** no new frontend unit tests (testing decision: API integration tests only). The existing `app.spec.ts` is only updated so CI stays green.
- **Database passwords:** no SQL-authentication password anywhere. Production signs in to Azure SQL as the App Service's managed identity (Entra, `Authentication=Active Directory Default`). The connection string lives only in App Service configuration, never in a committed `appsettings*.json`.
- **Data Protection keys:** they are not moved to Blob Storage. B1 has no slots, so the default `%HOME%` location persists across restarts (infrastructure.md risk register).
- **Production gating of the extraction endpoint:** S-02 replaces it.

## Implementation Approach

Use ASP.NET Core Identity for users, password hashing and lockout, with EF Core stores on SQL Server. Expose four small endpoints under `/api/auth` instead of `MapIdentityApi`, which would publish password-reset and email flows we don't support and has no logout. Authentication is Identity's application cookie, configured for a JSON API: 401 and 403 instead of redirects, HttpOnly, `SameSite=Strict`, `Secure` outside Development, and a 14-day sliding expiration.

A **fallback authorization policy** requiring an authenticated user makes every endpoint private by default. Only the routes listed under Desired End State opt out with `AllowAnonymous`.

The app applies pending migrations at startup, which fits one B1 instance with no pipeline secrets. The Angular app gets a small shell: an auth service holding the current user in a signal, a functional route guard that asks `/api/auth/me`, an interceptor that sends a 401 back to `/sign-in`, and three standalone routed components.

Tests are an xUnit project using `WebApplicationFactory<Program>` against real SQL Server, the same engine as production. Locally that is LocalDB; in CI it is a `mcr.microsoft.com/mssql/server` service container.

## Critical Implementation Details

- **Ordering with production:** from the moment the Phase 1 code is on `master`, the app runs migrations at startup and needs the `Expify` connection string. A push without it fails app start and the deploy smoke test. Complete Phase 4 change 1 (create Azure SQL and set the connection string) **before the first push of this change**. It can be done any time after Phase 1.
- **Fallback policy and the SPA:** `MapFallbackToFile("index.html")` and `MapFallback("/api/{**rest}")` must be marked `AllowAnonymous`. Otherwise a signed-out visitor gets 401 for the app shell itself instead of the sign-in page, and an unknown `/api` route returns 401 instead of 404.
- **401 instead of redirect:** set the application cookie's `Events.OnRedirectToLogin` to write 401 and `OnRedirectToAccessDenied` to write 403. Without this, `fetch` follows the redirect, receives the SPA's `index.html` with status 200, and the frontend treats the user as signed in.

## Phase 1: Data layer and Identity foundation

### Overview

Bring in EF Core with SQL Server and Identity's user store, create the first migration, and apply it at startup. There are no endpoints yet.

### Changes Required:

#### 1. Packages and tool manifest

**File**: `src/Expify.Api/Expify.Api.csproj`, `.config/dotnet-tools.json`

**Intent**: Add the EF Core and Identity packages on the 9.0.x line, and pin `dotnet-ef` for this repo so migrations are generated by a 9.x tool even though the machine has 10.x globally (AGENTS.md: net9.0 only).

**Contract**: Package references `Microsoft.AspNetCore.Identity.EntityFrameworkCore`, `Microsoft.EntityFrameworkCore.SqlServer` and `Microsoft.EntityFrameworkCore.Design` (private assets), all at the latest 9.0.x patch. A local tool manifest pins `dotnet-ef` 9.0.x, run as `dotnet tool run dotnet-ef` or `dotnet dotnet-ef`.

#### 2. User and DbContext

**File**: `src/Expify.Api/Data/AppUser.cs`, `src/Expify.Api/Data/AppDbContext.cs`

**Intent**: Define the account entity and the EF Core context that later slices extend with owner-scoped tables.

**Contract**: `AppUser : IdentityUser` with no extra fields yet. `AppDbContext : IdentityDbContext<AppUser>` in namespace `Expify.Api.Data`.

#### 3. Registration, connection string and startup migration

**File**: `src/Expify.Api/Program.cs`, `src/Expify.Api/appsettings.Development.json`

**Intent**: Register the DbContext and Identity core services against the `Expify` connection string, and apply pending migrations at startup in every environment.

**Contract**:
- **Connection string:** `ConnectionStrings:Expify`. Development uses LocalDB, `Server=(localdb)\MSSQLLocalDB;Database=Expify;Trusted_Connection=True;MultipleActiveResultSets=true`, in `appsettings.Development.json` (no secret). Production reads the App Service connection string named `Expify`, which is passwordless (`Authentication=Active Directory Default`, the managed identity). `appsettings.json` gets no connection string. `Microsoft.Data.SqlClient`, which EF Core SqlServer 9 brings in, supports that authentication mode with no extra package.
- **Missing connection string:** if it is missing outside Development, startup fails with a message naming `ConnectionStrings:Expify`.
- **Identity:** `AddIdentityCore<AppUser>` with EF stores and the sign-in manager. Password and lockout options are set in Phase 2.
- **Migration:** runs once after `Build()`, before the app starts listening, using a scoped `AppDbContext` and `Database.Migrate()`.

#### 4. Initial migration

**File**: `src/Expify.Api/Data/Migrations/*`

**Intent**: Create the Identity schema.

**Contract**: One migration named `InitialIdentity`, generated with the pinned tool. It creates the standard `AspNet*` tables only.

### Success Criteria:

#### Automated Verification:

- API builds: `dotnet build Expify.sln`
- The pinned tool resolves: `dotnet tool restore` succeeds and `dotnet dotnet-ef --version` reports 9.0.x
- No pending model changes: `dotnet dotnet-ef migrations has-pending-model-changes --project src/Expify.Api` reports none
- Starting the API with the `http` profile creates the LocalDB database `Expify` with the `AspNetUsers` table, and `/api/health` returns 200
- No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none

#### Manual Verification:

- The `Expify` database is visible in LocalDB (for example SQL Server Object Explorer or `sqlcmd -S "(localdb)\MSSQLLocalDB" -Q "SELECT name FROM sys.tables" -d Expify`) with the Identity tables and `__EFMigrationsHistory`

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human before proceeding to the next phase.

---

## Phase 2: Auth API and integration tests

### Overview

Add the four auth endpoints, configure the cookie, password and lockout rules, make every endpoint private by default, and prove it with an integration test project that also runs in CI.

### Changes Required:

#### 1. Authentication, cookie and authorization policy

**File**: `src/Expify.Api/Program.cs`

**Intent**: Turn on cookie authentication for a JSON API, and make authenticated access the default for every endpoint.

**Contract**:
- **Scheme:** `AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies()`. Call `UseAuthentication()` and `UseAuthorization()` after `UseForwardedHeaders` and before the endpoints.
- **Application cookie:**
  - Name `expify.auth`, HttpOnly, `SameSite=Strict`.
  - `SecurePolicy` is `Always` outside Development and `SameAsRequest` in Development, because the dev proxy is plain HTTP.
  - `ExpireTimeSpan` 14 days with `SlidingExpiration`.
  - `OnRedirectToLogin` writes 401 and `OnRedirectToAccessDenied` writes 403.
- **Fallback policy:** `AddAuthorization` with a fallback policy that requires an authenticated user.
- **Anonymous endpoints:** `.AllowAnonymous()` on `/api/health`, `MapFallback("/api/{**rest}")`, `MapFallbackToFile("index.html")`, the Development-only extraction endpoint, and register and login.

#### 2. Password and lockout rules

**File**: `src/Expify.Api/Program.cs`

**Intent**: Apply length-based passwords and brute-force lockout.

**Contract**:
- **Password:** `RequiredLength = 10`; `RequireDigit`, `RequireLowercase`, `RequireUppercase` and `RequireNonAlphanumeric` all false; `RequiredUniqueChars = 1`.
- **Lockout:** `MaxFailedAccessAttempts = 5`, `DefaultLockoutTimeSpan = 15 min`, `AllowedForNewUsers = true`.
- **User:** `RequireUniqueEmail = true`. The username is the email.

#### 3. Auth endpoints

**File**: `src/Expify.Api/Auth/AuthEndpoints.cs` (mapped from `Program.cs` before the `/api` fallback)

**Intent**: The smallest API the sign-in UI needs, with messages safe to show to a user.

**Contract**: A route group `/api/auth`. Bodies are JSON with camelCase fields, and errors are ProblemDetails.
- `POST /api/auth/register` `{ email, password }` (anonymous):
  - `201` `{ email }`, and the user is signed in with a persistent cookie.
  - `400` with the validation messages (invalid email, password too short).
  - `409` "An account with this email already exists."
- `POST /api/auth/login` `{ email, password }` (anonymous):
  - `200` `{ email }`, with a persistent cookie and lockout counting on.
  - `401` "Email or password is incorrect." for an unknown email or a wrong password (same message for both).
  - `401` "Too many attempts. Try again in 15 minutes." when locked out.
- `POST /api/auth/logout` (authenticated): `204`, and the cookie is cleared.
- `GET /api/auth/me` (authenticated): `200` `{ email }`, or `401` when signed out.

The email is trimmed before use. Identity's normalized email makes lookups case-insensitive.

#### 4. Integration test project

**File**: `tests/Expify.Api.Tests/Expify.Api.Tests.csproj`, `tests/Expify.Api.Tests/*`, `Expify.sln`, `src/Expify.Api/Program.cs`

**Intent**: Prove the access-control boundary on every build, against the same database engine as production.

**Contract**:
- **Project:** xUnit, `net9.0`, referencing `Microsoft.AspNetCore.Mvc.Testing` 9.0.x and the API project, and added to `Expify.sln`. `Program.cs` ends with `public partial class Program;` so `WebApplicationFactory<Program>` can see it.
- **Database:** the factory reads the connection string from the `EXPIFY_TEST_SQL` environment variable, falling back to LocalDB. It gives each test run its own database name (for example `Expify_Test_<guid>`), which startup migration creates, and deletes that database at the end.
- **Tests** (each a named test):
  - register creates the account and signs in
  - duplicate register returns 409
  - a short password returns 400
  - login with the right password returns 200 and the cookie works on `/me`
  - a wrong password and an unknown email return the same 401 message
  - the sixth attempt after 5 failures is locked out, even with the right password
  - logout ends the session (`/me` returns 401 afterwards)
  - a signed-out `GET /api/auth/me` returns 401 and is not a redirect
  - a signed-out unknown `/api/x` returns 404
  - `/api/health` is anonymous
  - the cookie has HttpOnly and `SameSite=Strict`
  - a cookie that is past its 14-day expiry no longer authenticates (use a fake `TimeProvider`)

#### 5. CI runs the API tests

**File**: `.github/workflows/deploy.yml`

**Intent**: Run the integration tests in the build job before publishing, so a broken auth boundary never deploys.

**Contract**:
- **Service container:** the `build` job gets a `services:` entry for `mcr.microsoft.com/mssql/server:2022-latest`, with `ACCEPT_EULA=Y`, a throwaway `MSSQL_SA_PASSWORD` (the container is ephemeral and the value is not a secret), port 1433 and a health check.
- **Test step:** a `Test API` step runs `dotnet test Expify.sln` with `EXPIFY_TEST_SQL` pointing at `localhost,1433` with `TrustServerCertificate=True`. It runs before `Publish API`.
- **Unchanged:** the `deploy` job gets no `environment:` key (AGENTS.md hard rule) and its trigger stays as is.

### Success Criteria:

#### Automated Verification:

- API builds: `dotnet build Expify.sln`
- Integration tests pass against LocalDB: `dotnet test Expify.sln`
- No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none
- With the API running on the `http` profile, a signed-out `curl -i http://localhost:5066/api/auth/me` returns 401 with no `Location` header, and `curl http://localhost:5066/api/health` returns 200
- The extraction endpoint is still reachable signed out in Development: `POST /api/dev/receipts/extract?model=unknown` with a photo returns 400, not 401

#### Manual Verification:

- After the change is pushed on a branch or PR, the GitHub Actions build job shows the `Test API` step passing against the SQL Server container (or the workflow change is reviewed and accepted to be proven on the first push)

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human before proceeding to the next phase.

---

## Phase 3: Angular sign-in shell

### Overview

Replace the starter placeholder with the app shell: sign-in and register pages, a gated home page, and the client-side auth state that S-02 builds on.

### Changes Required:

#### 1. Auth state and HTTP handling

**File**: `src/Expify.Web/src/app/auth/auth.service.ts`, `src/Expify.Web/src/app/auth/auth.interceptor.ts`, `src/Expify.Web/src/app/app.config.ts`

**Intent**: One place that knows who is signed in, and a global rule that a 401 from the API sends the user to sign in.

**Contract**:
- **AuthService** (root-provided) exposes:
  - a `user` signal holding `{ email } | null`
  - `loadMe()`, which calls `GET /api/auth/me` once and caches the result; a 401 sets `null`
  - `login(email, password)` and `register(email, password)`, which set `user` on success
  - `logout()`, which calls `POST /api/auth/logout`, then sets `null` and navigates to `/sign-in`
- **Interceptor:** a functional interceptor registered with `provideHttpClient(withFetch(), withInterceptors([...]))`. On a 401 from any `/api` call other than `/api/auth/login` and `/api/auth/me`, it clears `user` and navigates to `/sign-in`.

#### 2. Routes and guard

**File**: `src/Expify.Web/src/app/app.routes.ts`, `src/Expify.Web/src/app/auth/auth.guard.ts`

**Intent**: Gate app pages, and keep signed-in users away from the sign-in forms.

**Contract**:
- **Routes:**
  - `''` → home, with `canActivate: [authGuard]`
  - `'sign-in'` → sign-in, with `canActivate: [guestGuard]`
  - `'register'` → register, with `canActivate: [guestGuard]`
  - `'**'` → redirect to `''`
- **Guards:** both are functional `CanActivateFn`s that await `loadMe()`. `authGuard` returns a `UrlTree` to `/sign-in` when there is no user. `guestGuard` returns a `UrlTree` to `''` when there is one.

#### 3. Pages

**File**: `src/Expify.Web/src/app/pages/sign-in/*`, `src/Expify.Web/src/app/pages/register/*`, `src/Expify.Web/src/app/pages/home/*`

**Intent**: Usable on a phone, with clear errors.

**Contract**:
- **Components:** standalone and reactive-forms based.
- **Inputs:** `type="email"` with `autocomplete="username"` (sign-in) or `"email"` (register), and `type="password"` with `autocomplete="current-password"` / `"new-password"`.
- **Submit:** the button is disabled while a request is pending.
- **Errors:** the API's ProblemDetails `detail` (or the validation messages) appears above the form. Register checks the 10-character minimum on the client too.
- **Navigation:** each form links to the other ("Create an account" / "Already have an account? Sign in").
- **Home:** shows the app name, "Signed in as <email>" and a Sign out button.
- **Layout:** a single column with full-width inputs at 360 px wide, and no horizontal scroll.

#### 4. Root component and global styles

**File**: `src/Expify.Web/src/app/app.html`, `src/Expify.Web/src/app/app.ts`, `src/Expify.Web/src/styles.scss`, `src/Expify.Web/src/index.html`, `src/Expify.Web/src/app/app.spec.ts`

**Intent**: Remove the CLI placeholder, keep shared form styles global so component styles stay under the 8 kB budget, and keep the existing spec meaningful.

**Contract**:
- **Root component:** `app.html` becomes just `<router-outlet />`.
- **Global styles:** `styles.scss` gets a minimal base: box-sizing, a system font stack, and form, input and button styles.
- **Page title:** `index.html` `<title>` becomes `Expify`.
- **Spec:** `app.spec.ts` drops the "Hello, expify-web" assertion and checks that the app creates and renders a `router-outlet`. AGENTS.md says to update it when `app.html` is replaced.

### Success Criteria:

#### Automated Verification:

- Frontend tests pass: `npx ng test --watch=false` (in `src/Expify.Web`)
- Production build passes within budgets: `npm run build` (in `src/Expify.Web`)
- Formatting is clean: `npx prettier --check .` (in `src/Expify.Web`)
- API tests still pass: `dotnet test Expify.sln`

#### Manual Verification:

- With the API on the `http` profile and `npm start`, opening `http://localhost:4200/` while signed out lands on `/sign-in`
- Register a new account, then land on home showing "Signed in as <email>"
- Reload: still signed in. Sign out, and land on `/sign-in`; opening `/` again redirects back to `/sign-in`
- A wrong password shows "Email or password is incorrect."; a duplicate email on register shows the 409 message; a 9-character password is refused on the client
- In browser dev tools at a 360 px phone width, all three pages are usable with no horizontal scroll, and the `expify.auth` cookie is HttpOnly and `SameSite=Strict`

**Implementation Note**: After completing this phase and all automated verification passes, pause here for manual confirmation from the human before proceeding to the next phase.

---

## Phase 4: Production database and go-live

### Overview

Bring Azure SQL online, document the new local setup, and verify sign-in on the live site.

### Changes Required:

#### 1. Azure SQL and connection string (user action)

**File**: — (Azure resources and App Service configuration)

**Intent**: Give production the database that startup migration needs. Do this **before the first push of this change**; see Critical Implementation Details.

**Contract**: You (the user) create the following in `rg-expify`, Poland Central. You reported them done on 2026-12-10:
- **Server:** an Azure SQL logical server with a Microsoft Entra admin.
- **Database:** on the **free offer**, with the free-limit behaviour set to "continue using the database for additional charges" plus a budget alert, or auto-pause no shorter than 1 hour (infrastructure.md risk register).
- **Firewall:** "Allow Azure services and resources to access this server" turned on.
- **App identity:** `expify-adr` has a **system-assigned managed identity**.
- **Database user:** created for that identity by the Entra admin with `CREATE USER [expify-adr] FROM EXTERNAL PROVIDER;`. It needs schema-change rights, because migrations run at startup: `ALTER ROLE db_owner ADD MEMBER [expify-adr];`, or `db_ddladmin` plus `db_datareader` plus `db_datawriter`.
- **Connection string:** an App Service connection string named `Expify`, type `SQLAzure`, on `expify-adr`. It is passwordless, with `Authentication=Active Directory Default` and `Encrypt=True`.

The agent may verify names only, for example `az webapp config connection-string list -g rg-expify -n expify-adr --query [].name` and `az webapp identity show -g rg-expify -n expify-adr --query type`, never values. If the managed identity or its database user is missing, the app fails to start on the first push and the deploy smoke test fails.

#### 2. Documentation

**File**: `README.md`, `AGENTS.md`

**Intent**: Keep the onboarding docs true now that a database and a test project exist.

**Contract**:
- **README:** a LocalDB prerequisite, how the database is created (startup migration), `dotnet test Expify.sln` in the Building and testing table, and the `dotnet tool restore` / `dotnet dotnet-ef migrations add <Name> --project src/Expify.Api` workflow.
- **AGENTS.md:**
  - Replace "The API has no test project yet" with the test project and how to run one test.
  - Note that every endpoint is gated unless marked `AllowAnonymous`.
  - Note that migrations apply at startup, so they must be additive and forward-compatible.

#### 3. Live verification

**File**: — (production)

**Intent**: Prove the outcome on the deployed site after you push.

**Contract**: The deploy workflow passes, including the new `Test API` step and the `/api/health` smoke test. The checks below then pass against `https://expify-adr.azurewebsites.net`.

### Success Criteria:

#### Automated Verification:

- Documentation mentions the test project: `grep -n "dotnet test Expify.sln" README.md AGENTS.md` finds both files
- All local checks still pass: `dotnet test Expify.sln`, `npx ng test --watch=false` and `npm run build` (in `src/Expify.Web`)
- A signed-out `curl -s -o /dev/null -w "%{http_code}" https://expify-adr.azurewebsites.net/api/auth/me` returns 401, and `/api/health` returns 200 (after the user pushes)

#### Manual Verification:

- The Azure SQL database exists with the free offer and the agreed pause or charge setting. `expify-adr` has a system-assigned managed identity with a database user that can change the schema, and a passwordless connection string named `Expify`
- The GitHub Actions run for the push is green, including `Test API` and the health smoke test
- On a phone, `https://expify-adr.azurewebsites.net` redirects to sign-in. Registering, reloading, signing out and signing in all work, and the cookie is `Secure`, HttpOnly and `SameSite=Strict`
- Two different accounts each see only their own email on the home page

**Implementation Note**: After completing this phase and all automated verification passes, pause for the human's final confirmation.

---

## Testing Strategy

### Unit Tests:

- None added. The behaviour is in framework configuration and thin endpoints, so integration tests give better coverage. The frontend keeps only the updated `app.spec.ts` (decision: API integration tests only).

### Integration Tests:

- `tests/Expify.Api.Tests` covers register, duplicate and short-password errors, login, the identical wrong-password and unknown-email message, lockout after 5 failures, logout, signed-out 401 without a redirect, the anonymous health endpoint and `/api` 404 fallback, the cookie flags, and the 14-day expiry. They run locally against LocalDB and in CI against a SQL Server container.

### Manual Testing Steps:

1. Local: walk through register, reload, sign out and sign in in the browser at phone width; check the error messages and the cookie flags.
2. Production: repeat on the live site from a phone, with two accounts.
3. Confirm a signed-out API call returns 401 on the live site.

## Performance Considerations

- Startup migration adds a schema check at every start. On the Azure SQL free offer a paused database must resume first, which can take seconds. The free-limit setting in Phase 4 change 1 avoids mid-month pauses.
- Password hashing (Identity's PBKDF2) costs tens of milliseconds per login, which is negligible at this scale.

## Migration Notes

- This is the first migration. Nothing in production exists yet, so there is no data to migrate.
- From now on, migrations run at app start. Write them additive and forward-compatible. A failing migration stops the app, and rollback means redeploying the previous artifact (README Rollback). EF Core does not roll schema back automatically.

## References

- Roadmap item: `context/foundation/roadmap.md` (S-01 `email-password-sign-in`)
- PRD: `context/foundation/prd.md` (FR-001, Access Control, NFR privacy, NFR mobile)
- Infrastructure: `context/foundation/infrastructure.md` (Azure SQL free offer, Secrets, forwarded headers, risk register)
- Dev-only and fallback patterns: `src/Expify.Api/Program.cs:24-31`, `:57-64`, `:67`, `:70`
- CI workflow: `.github/workflows/deploy.yml` (build job, smoke test at line 89)
- Previous change: `context/archive/2026-11-04-extraction-provider-spike/` (dev extraction endpoint stays anonymous)

## Progress

> Convention: `- [ ]` pending, `- [x]` done. Append ` — <commit sha>` when a step lands. Do not rename step titles. See `references/progress-format.md`.

### Phase 1: Data layer and Identity foundation

#### Automated

- [x] 1.1 API builds: `dotnet build Expify.sln` — 9cce1fc
- [x] 1.2 The pinned tool resolves: `dotnet tool restore` succeeds and `dotnet dotnet-ef --version` reports 9.0.x — 9cce1fc
- [x] 1.3 No pending model changes: `dotnet dotnet-ef migrations has-pending-model-changes --project src/Expify.Api` reports none — 9cce1fc
- [x] 1.4 Starting the API with the `http` profile creates the LocalDB database `Expify` with the `AspNetUsers` table, and `/api/health` returns 200 — 9cce1fc
- [x] 1.5 No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none — 9cce1fc

#### Manual

- [x] 1.6 The `Expify` database is visible in LocalDB with the Identity tables and `__EFMigrationsHistory` — 9cce1fc

### Phase 2: Auth API and integration tests

#### Automated

- [x] 2.1 API builds: `dotnet build Expify.sln` — 520b0d6
- [x] 2.2 Integration tests pass against LocalDB: `dotnet test Expify.sln` — 520b0d6
- [x] 2.3 No vulnerable packages: `dotnet list Expify.sln package --vulnerable --include-transitive` reports none — 520b0d6
- [x] 2.4 A signed-out `GET /api/auth/me` returns 401 with no `Location` header, and `/api/health` returns 200 — 520b0d6
- [x] 2.5 The extraction endpoint is still reachable signed out in Development (`model=unknown` with a photo returns 400, not 401) — 520b0d6

#### Manual

- [x] 2.6 The GitHub Actions build job shows `Test API` passing against the SQL Server container (or the workflow change is accepted to be proven on the first push) — 520b0d6

### Phase 3: Angular sign-in shell

#### Automated

- [x] 3.1 Frontend tests pass: `npx ng test --watch=false` — bf160ba
- [x] 3.2 Production build passes within budgets: `npm run build` — bf160ba
- [x] 3.3 Formatting is clean: `npx prettier --check .` — bf160ba
- [x] 3.4 API tests still pass: `dotnet test Expify.sln` — bf160ba

#### Manual

- [x] 3.5 Opening `http://localhost:4200/` while signed out lands on `/sign-in` — bf160ba
- [x] 3.6 Register a new account and land on home showing "Signed in as <email>" — bf160ba
- [x] 3.7 Reload keeps the session; Sign out lands on `/sign-in`, and `/` redirects back to `/sign-in` — bf160ba
- [x] 3.8 A wrong password, a duplicate email and a 9-character password each show the right message — bf160ba
- [x] 3.9 At a 360 px phone width all three pages are usable with no horizontal scroll, and the `expify.auth` cookie is HttpOnly and `SameSite=Strict` — bf160ba

### Phase 4: Production database and go-live

#### Automated

- [x] 4.1 Documentation mentions the test project: `grep -n "dotnet test Expify.sln" README.md AGENTS.md` finds both files — 2203c3a
- [x] 4.2 All local checks still pass: `dotnet test Expify.sln`, `npx ng test --watch=false`, `npm run build` — 2203c3a
- [x] 4.3 A signed-out `GET https://expify-adr.azurewebsites.net/api/auth/me` returns 401, and `/api/health` returns 200 — 2203c3a

#### Manual

- [x] 4.4 The Azure SQL database exists with the free offer and the agreed pause or charge setting; `expify-adr` has a system-assigned managed identity with a schema-capable database user and a passwordless connection string named `Expify` — 2203c3a
- [x] 4.5 The GitHub Actions run for the push is green, including `Test API` and the health smoke test — 2203c3a
- [x] 4.6 On a phone, the live site's register, reload, sign-out and sign-in flow works, and the cookie is `Secure`, HttpOnly and `SameSite=Strict` — 2203c3a
- [x] 4.7 Two different accounts each see only their own email on the home page — 2203c3a
