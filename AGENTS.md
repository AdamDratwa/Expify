# Repository Guidelines

Expify is a personal spending tracker built around receipts. It has an ASP.NET Core Web API on .NET 9 (`src/Expify.Api`) and an Angular 22 frontend (`src/Expify.Web`). Product scope is in @context/foundation/prd.md. Email and password sign-in, adding a receipt (upload, AI extraction, review, save) and the monthly breakdown of spending by category are built; category limits are not yet.

## Hard rules

- Never write to `context/archive/`. It is read-only. Put in-flight work in `context/changes/<change-id>/`.
- Target `net9.0` only. `global.json` pins SDK 9.0.x. An earlier scaffold silently used the machine's SDK 10 and had to be redone.
- Map every endpoint the frontend calls under `/api/...`. The dev proxy (@src/Expify.Web/proxy.conf.json) forwards only `/api` to `http://localhost:5066` and does not rewrite the path. Sign-in relies on that single origin for cookies.
- When working on the frontend, run the API with the `http` launch profile. Under `https`, `UseHttpsRedirection` redirects proxied calls to port 7091 and breaks the proxy.
- Every endpoint requires a signed-in user unless it is marked `.AllowAnonymous()`. A fallback authorization policy enforces this, so a new endpoint is gated by default. Mark an endpoint anonymous only on purpose. These are anonymous: the health endpoint, register, login, the `/api/{**rest}` 404 fallback and the SPA fallback, plus, in Development only, `/openapi/v1.json` and the extraction spike endpoint. Register and login are also rate-limited per client IP (`Auth:RateLimitPerMinute`, default 10).
- Migrations apply at app startup, locally and in production. Write them additive and forward-compatible. A failing migration stops the app, and EF Core does not roll schema back.
- Photo storage must be configured or the app does not start: `Storage:Photos:BlobServiceUri` (production, App Service setting `Storage__Photos__BlobServiceUri`) or `Storage:Photos:LocalPath` (Development and tests). Add any new required setting to App Service before pushing the code that needs it.
- Every receipt read or write filters by the caller's user id in the query itself, and returns 404, not 403, for another user's receipt. Build photo names on the server (`<userId>/<receiptId>.<ext>`), never from client input.
- Never commit a production connection string or secret. Production reads the App Service connection string `Expify` (passwordless, managed identity). Only the LocalDB connection string is in `appsettings.Development.json`.
- Never commit `src/Expify.Api/wwwroot/`. CI generates it from the Angular build, and it is in `.gitignore`.
- Every push to `master` deploys to production (`https://expify-adr.azurewebsites.net`). Don't push. The user pushes, and does every GitHub web UI action (secrets, re-runs, rollback) by hand; `gh` is not available.
- Don't add an `environment:` key to the deploy job. It changes the OIDC subject and breaks `azure/login`. The federated credential subject uses numeric IDs: `repo:AdamDratwa@22412061/Expify@1444649362:ref:refs/heads/master`.

## Project Structure

- `src/Expify.Api/`: a minimal API. Startup and the endpoint map are in `Program.cs`. The auth endpoints are in `Auth/`, the receipt endpoints (including the monthly summary) and save validation in `Receipts/`, the photo store (Blob and local folder) in `Storage/`, the OpenRouter extractor and the fixed category list in `Extraction/`, and the EF Core context, `AppUser`, `Receipt` and migrations in `Data/`.
- `tests/Expify.Api.Tests/`: xUnit integration tests using `WebApplicationFactory<Program>` against a real SQL Server database.
- `src/Expify.Web/`: a standalone Angular app. Providers are in `src/app/app.config.ts`, routes in `src/app/app.routes.ts`, auth state, guards and the 401 interceptor in `src/app/auth/`, and pages in `src/app/pages/`.
- `context/` holds planning docs (`foundation/`) and change records (`changes/`).

## Build and Development Commands

- `dotnet build Expify.sln` builds the API and its test project. The Angular app is not in the solution.
- How to start the API and the frontend is described in @README.md. The API needs SQL Server LocalDB locally.
- New migration: `dotnet tool restore`, then `dotnet dotnet-ef migrations add <Name> --project src/Expify.Api`. Use the pinned local tool, not a global `dotnet-ef` 10.x.
- `npm run build` fails if the initial bundle is over 1 MB or any component style is over 8 kB. Shared styles go in `src/styles.scss`.
- Audit commands are in @README.md.

## Coding Style

- No linter is configured. The frontend uses Prettier (@src/Expify.Web/.prettierrc), which has no npm script. Run `npx prettier --check .` in `src/Expify.Web`.

## Testing Guidelines

- API tests: `dotnet test Expify.sln`. To run one test: `dotnet test Expify.sln --filter "FullyQualifiedName~Logout_ends_the_session"`.
- Each API test run creates and deletes a throwaway `Expify_Test_<guid>` database on LocalDB, or on the server in `EXPIFY_TEST_SQL`. CI sets it to a SQL Server container.
- To run one frontend spec: `npx ng test --watch=false --include src/app/app.spec.ts`.
- `src/app/app.spec.ts` checks that the root component renders a `router-outlet`.

## Commit and Pull Request Guidelines

- Commits use Conventional Commits with the change id as the scope, for example `feat(email-password-sign-in): Auth API and integration tests (p2)`.
- The deploy workflow in .github/workflows/ must trigger on master. Don't rename the branch or target master unless the README and tech-stack notes are updated in the same change
