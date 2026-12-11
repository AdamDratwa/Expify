# Email and Password Sign-In — Plan Brief

> Full plan: `context/changes/email-password-sign-in/plan.md`

## What & Why

Add accounts to Expify (roadmap S-01, PRD FR-001 and Access Control). A visitor can register with an email and password, sign in, stay signed in on their phone, and sign out. Anything behind `/api` and every app page is refused while signed out. This slice also brings in the first database, so S-02 can save every receipt with an owner from day one.

## Starting Point

The API is a minimal `Program.cs` with no authentication or data layer. It does already trust forwarded headers, which `Secure` cookies behind App Service need. The Angular app is the untouched starter. Azure SQL is planned in infrastructure.md but not created yet. LocalDB and `dotnet-ef` are installed locally, and CI has no database or API tests.

## Desired End State

Opening the site while signed out goes to `/sign-in`. A new user registers with a password of at least 10 characters and lands on a home page showing "Signed in as <email>" with Sign out. The session lasts 14 days, renewed on use, and five wrong passwords lock the account for 15 minutes. A signed-out `/api` call gets `401`. Accounts live in SQL Server: LocalDB locally, Azure SQL in production. An integration test project guards all of this in CI.

## Key Decisions Made

| Decision | Choice | Why (1 sentence) |
| --- | --- | --- |
| How accounts are created | Open self-registration | Smallest option that still lets anyone create isolated accounts without database access. |
| Auth approach | ASP.NET Core Identity with our own `/api/auth/{register,login,logout,me}` | Framework-grade hashing and lockout, without `MapIdentityApi`'s unused reset and email endpoints. |
| Data store | LocalDB in Development, Azure SQL (free offer) in production, created now | One engine and one migration set everywhere, and production sign-in works when this ships. |
| Database sign-in (production) | Passwordless: the App Service managed identity (Entra, `Active Directory Default`); connection string only in App Service config | No password to leak or rotate, and nothing about production infrastructure in the public repo (changed on 2026-12-10 from the original SQL-password plan). |
| Migrations in production | Applied at app startup | No pipeline secrets, and it fits a single B1 instance; rollback is redeploying the previous artifact. |
| Session | 14-day sliding persistent cookie | A phone-first habit app shouldn't ask for a password at every receipt. |
| Passwords and lockout | At least 10 characters with no composition rules; 5 failures lock for 15 min | Length beats complexity, and lockout blunts brute force on a public site. |
| Signed-in landing | Minimal gated home shell, plus `/sign-in` and `/register` | Proves gating end to end and gives S-02 a shell to build into. |
| Testing | xUnit API integration tests only, against SQL Server (LocalDB locally, a container in CI) | Guards the privacy boundary on every build without SQLite provider drift. |
| Default access | Fallback policy: every endpoint requires sign-in unless marked anonymous | Future endpoints are private by default, so nobody can forget to gate one. |
| CSRF | `SameSite=Strict` HttpOnly cookie on one origin, no antiforgery tokens | The SPA and API share one origin and the auth endpoints are JSON-only. |

## Scope

**In scope:**
- Identity user store, the first EF Core migration, and migration at startup
- Four auth endpoints, cookie settings, password and lockout rules, gated by default
- xUnit integration test project, run in CI against a SQL Server container
- Angular auth service, guard and 401 interceptor; sign-in, register and home pages
- Azure SQL, the managed identity with its database user, and the passwordless connection string (by you, reported done 2026-12-10); README and AGENTS.md updates; live check

**Out of scope:**
- Password reset, email confirmation, account deletion, two-factor, external sign-in, roles
- Invite-gated registration and a "Remember me" toggle
- Receipts and any owned data (S-02)
- New frontend unit tests (only `app.spec.ts` is updated)
- A SQL-authentication password, and Data Protection keys in Blob Storage

## Architecture / Approach

The browser talks only to the same origin (the Angular dev proxy locally, `wwwroot` in production). Identity's application cookie, tuned to return 401 instead of redirecting, authenticates `/api` calls, and a fallback authorization policy denies anything not marked `AllowAnonymous`. Identity's EF Core stores keep users in SQL Server, and the app migrates the schema at startup. On the client, an `AuthService` signal holds the current user, a guard calls `/api/auth/me` before gated routes, and an interceptor sends any unexpected 401 back to `/sign-in`.

## Phases at a Glance

| Phase | What it delivers | Key risk |
| --- | --- | --- |
| 1. Data layer and Identity foundation | EF Core and Identity packages, `AppDbContext`, first migration, LocalDB, startup migration, pinned `dotnet-ef` 9.x | A 10.x tool generating migrations for net9 (avoided by the local tool manifest) |
| 2. Auth API and integration tests | `/api/auth/*`, cookie, password and lockout rules, gate-by-default, xUnit project, CI SQL container | The fallback policy accidentally gating the SPA shell or `/api` 404; the cookie redirecting instead of returning 401 |
| 3. Angular sign-in shell | Routes, guard, interceptor, sign-in, register and home pages; placeholder removed | Component style budget (8 kB); the placeholder spec breaking CI |
| 4. Production database and go-live | Azure SQL plus the `Expify` connection string (you), docs, live end-to-end check | Pushing before the database exists breaks app start and the deploy smoke test |

**Prerequisites:** Azure SQL, the `expify-adr` managed identity with a schema-capable database user, and the passwordless `Expify` connection string (Phase 4 change 1) must exist **before the first push of this change**. You reported them done on 2026-12-10; they are not independently verified, because `az` needs MFA. LocalDB must be installed locally (it is).
**Estimated effort:** about 3–4 sessions across 4 phases. Phase 2 is the largest.

## Open Risks & Assumptions

- **Push ordering:** every push after Phase 1 needs the production connection string, or app start and the deploy smoke test fail.
- **Managed identity rights:** startup migration needs schema-change rights (`db_owner`, or `db_ddladmin` with reader and writer). If the identity's database user lacks them, the first push fails at app start; the App Service log then shows a SQL permission error.
- **Free-offer pause:** a paused Azure SQL free database slows the first request; the Phase 4 setting avoids mid-month pauses.
- **Open registration:** anyone with the URL can create an account. That is acceptable because accounts see only their own data, but it is a deliberate choice.
- **Error messages:** the duplicate-email and lockout messages reveal that an email has an account. This was accepted for clarity in a personal app.
- **CI container:** the container image tag `2022-latest` and its health check are assumed to work on `ubuntu-latest`. They are proven on the first CI run (2.6).

## Success Criteria (Summary)

- On a phone, you can register, stay signed in across visits, sign out, and sign back in on the live site.
- Signed out, every app page sends you to sign-in, and every gated `/api` call returns 401.
- Each account sees only its own identity. The tests that prove the boundary run on every push.
