# Expify

Expify is a personal spending tracker built around receipts. You photograph a receipt, AI reads the store, date, items, categories and total, you check and correct the result, and the saved receipt shows up in a monthly breakdown of spending by category. You can set a monthly limit per category, and the app warns you when a category goes over it.

> **Status:** early development, deployed at <https://expify-adr.azurewebsites.net>. Email and password sign-in works, you can add a receipt (upload a photo, review the extracted fields and save it), and the home page shows each month's spending broken down by category. Category limits are planned for the MVP and are not built yet.

## MVP features

- Sign in with email and password; each account sees only its own receipts and photos.
- Upload a receipt photo and get the extracted fields within about 20 seconds.
- Review and correct every extracted field before saving. Nothing is saved without your review.
- View the month's spending as a chart, grouped by category, with a total.
- Set a monthly limit per category and see a warning next to any category that exceeds it.
- Works in a mobile phone browser.

Out of scope for the MVP: natural-language questions about spending, email or push alerts, and month-to-month progress comparison. See [context/foundation/prd.md](context/foundation/prd.md) for the full requirements.

## Tech stack

| Part | Technology | Location |
| --- | --- | --- |
| Backend API | ASP.NET Core Web API, .NET 9, ASP.NET Core Identity | [src/Expify.Api](src/Expify.Api) |
| Database | EF Core 9 on SQL Server (LocalDB locally, Azure SQL in production) | [src/Expify.Api/Data](src/Expify.Api/Data) |
| Photo storage | Azure Blob Storage through the App Service managed identity (a local folder in Development) | [src/Expify.Api/Storage](src/Expify.Api/Storage) |
| Receipt extraction | OpenRouter (vision model, alias `gpt`) | [src/Expify.Api/Extraction](src/Expify.Api/Extraction) |
| API tests | xUnit with `WebApplicationFactory` | [tests/Expify.Api.Tests](tests/Expify.Api.Tests) |
| Frontend | Angular 22, SCSS, Vitest | [src/Expify.Web](src/Expify.Web) |
| Hosting | Azure App Service (Linux B1, Poland Central), app `expify-adr` | <https://expify-adr.azurewebsites.net> |
| CI/CD | GitHub Actions, deploy on push to `master` | [.github/workflows/deploy.yml](.github/workflows/deploy.yml) |

The reasoning behind these choices is in [context/foundation/tech-stack.md](context/foundation/tech-stack.md).

## Repository layout

```
Expify.sln              Solution file (API and API test projects)
global.json             Pins the .NET SDK to 9.0.x
.config/                Local .NET tool manifest (dotnet-ef)
src/
  Expify.Api/           ASP.NET Core Web API
  Expify.Web/           Angular frontend
tests/
  Expify.Api.Tests/     API integration tests
context/
  foundation/           Product and stack decisions (PRD, tech stack, shaping notes)
  changes/              Records of in-progress changes
  archive/              Completed changes (read-only)
```

## Getting started

### Prerequisites

- [.NET SDK 9.0](https://dotnet.microsoft.com/download/dotnet/9.0) (pinned in [global.json](global.json); later 9.0 feature bands also work)
- [Node.js](https://nodejs.org/) with npm 11 (the frontend declares `npm@11.20.0`)
- SQL Server LocalDB (`(localdb)\MSSQLLocalDB`), which ships with Visual Studio or the SQL Server Express installer

### Run the API

```bash
dotnet run --project src/Expify.Api
```

The API listens on `http://localhost:5066` (the `http` launch profile). Use `--launch-profile https` to also serve `https://localhost:7091`. In Development, the OpenAPI document is available at `/openapi/v1.json`.

On startup the API applies any pending EF Core migrations, so the first run creates the LocalDB database `Expify` with the Identity tables. The local connection string is in `src/Expify.Api/appsettings.Development.json`. Production reads the App Service connection string `Expify`; no production connection string is committed.

Receipt photos are stored in `src/Expify.Api/App_Data/receipt-photos` in Development (git-ignored) and in the private `receipts` Blob container in production (`Storage:Photos:BlobServiceUri`). The API does not start unless one of `Storage:Photos:BlobServiceUri` or `Storage:Photos:LocalPath` is set. Reading a receipt needs an OpenRouter key in user secrets:

```bash
dotnet user-secrets set "Extraction:OpenRouter:ApiKey" "<your key>" --project src/Expify.Api
```

Without it the API still starts, but every extraction fails with "We couldn't read this receipt." and you can enter the receipt by hand.

Every endpoint requires a signed-in user unless it is marked `AllowAnonymous`. The anonymous ones are health, register, login, the `/api` 404 fallback and the SPA itself, plus, in Development only, the OpenAPI document and the extraction spike endpoint. Register and login together allow 10 requests per minute per client IP (`Auth:RateLimitPerMinute`). Sign in through the frontend, or call `POST /api/auth/register` and `POST /api/auth/login`; the session is the `expify.auth` cookie.

### Database migrations

```bash
dotnet tool restore
dotnet dotnet-ef migrations add <Name> --project src/Expify.Api
```

`dotnet tool restore` installs the pinned `dotnet-ef` 9.0.x from [.config/dotnet-tools.json](.config/dotnet-tools.json). Migrations live in `src/Expify.Api/Data/Migrations` and apply at the next app start, locally and in production. Keep them additive and forward-compatible: a failing migration stops the app, and EF Core does not roll schema back.

### Run the frontend

```bash
cd src/Expify.Web
npm install
npm start
```

Open `http://localhost:4200`. The dev server forwards requests under `/api` to the API on `http://localhost:5066` (see [proxy.conf.json](src/Expify.Web/proxy.conf.json)), so the browser talks to one origin and sign-in can use same-origin cookies. Start the API first.

## Building and testing

| Task | Command |
| --- | --- |
| Build the API | `dotnet build Expify.sln` |
| API integration tests | `dotnet test Expify.sln` |
| Build the frontend | `npm run build` (in `src/Expify.Web`; output in `dist/`) |
| Frontend unit tests | `npm test` (in `src/Expify.Web`) |
| Check frontend formatting | `npx prettier --check .` (in `src/Expify.Web`) |
| Check API packages for vulnerabilities | `dotnet list Expify.sln package --vulnerable --include-transitive` |
| Check frontend packages for vulnerabilities | `npm audit` (in `src/Expify.Web`) |

The API tests create a throwaway database `Expify_Test_<guid>` on LocalDB for each run and drop it afterwards. To use another SQL Server, set `EXPIFY_TEST_SQL` to a connection string for that server (the tests replace any database name); CI does this with a SQL Server container.

## Deploy

Every push to `master` runs [deploy.yml](.github/workflows/deploy.yml):

1. **build:** frontend tests and build, copy the SPA into `src/Expify.Api/wwwroot/`, `dotnet publish`, and upload the `publish/` folder as the artifact `app-<sha>` (kept 90 days).
2. **deploy:** sign in to Azure with OIDC (no stored password), deploy the artifact to `expify-adr`, then smoke-test `/api/health`.

Pull requests to `master` run only the build job. The workflow can also be started by hand from the Actions tab.

GitHub settings the workflow needs (Settings → Secrets and variables → Actions):

- Secrets: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`
- Variable: `AZURE_WEBAPP_NAME` = `expify-adr`

**Rollback:** in the Actions tab, open the last good run and choose "Re-run all jobs". If that run's code no longer builds, download its `app-<sha>` artifact, zip the contents, and run:

```powershell
az webapp deploy -g rg-expify -n expify-adr --src-path app.zip --type zip
```

**Logs:** `az webapp log tail -g rg-expify -n expify-adr`

Full deploy history and setup steps are in [context/deployment/deploy-plan.md](context/deployment/deploy-plan.md).

## Project documents

- [Product requirements](context/foundation/prd.md)
- [Tech stack decision](context/foundation/tech-stack.md)
- [Infrastructure decision](context/foundation/infrastructure.md)
- [Deploy plan and log](context/deployment/deploy-plan.md)
- [Shaping notes](context/foundation/shape-notes.md)
- [Bootstrap verification log](context/changes/bootstrap-verification/verification.md)
