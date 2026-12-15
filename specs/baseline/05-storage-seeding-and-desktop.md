# Baseline 05 — Storage Abstraction, Seeding, Docker & Desktop Host

- **Baseline Status:** Synchronized with code (`2026-12-15`, post-Change `003-azure-free-tier-readiness`)
- **Key Files:** `AzuriteBlobStorageService.cs`, `LocalFileSystemBlobStorageService.cs`, `StorageOptions.cs`, `SqlTransientRetryHelper.cs`, `SystemBaselineSeeder.cs`, `DemoDataSeeder.cs`, `SyntheticKsefXmlGenerator.cs`, `SyntheticGoPosCsvGenerator.cs`, `Profitics.Desktop/Program.cs`, `docker-compose.yml`, `docker-compose.demo.yml`, `Dockerfile`, `.env.example`, `infra/main.bicep`, `.github/workflows/deploy-azure.yml`, `.github/workflows/ksef-cron.yml`, `docs/AZURE_DEPLOYMENT.md`

---

## 1. Blob Storage Abstraction (`IBlobStorageService`)

Selected in `KsefStorageModuleExtensions.cs` via `Storage:Provider`:
- **`"LocalFileSystem"` (case-insensitive):** Registers `LocalFileSystemBlobStorageService` storing artifacts under `Storage:LocalBasePath` (default `%LocalApplicationData%/Profitics/storage`). Enforces `SanitizeSegment` and `Path.GetFullPath` containment checks.
- **Any other value (`"Azurite"` or `"AzureBlob"`, default `"Azurite"`):** Registers `AzuriteBlobStorageService` backed by `BlobServiceClient` (`ConnectionStrings:BlobStorage`, fallback `UseDevelopmentStorage=true`) with thread-safe container creation (`CreateIfNotExistsAsync`).
- **Containers (`BlobContainers`):** `raw-invoices`, `raw-sales-reports`, `ksef-certificates`, `manual-attachments`.

---

## 2. Seeding (`SystemBaselineSeeder` vs `DemoDataSeeder`)

1. **Migration `HasData` Seeds:**
   - 7 system `CostCategories` (`CostCategoryConfiguration`).
   - 20 default `SalesProductRules` (`SalesProductRuleConfiguration` — retained in `Iteration2` migration, while 14 `CategorizationRules` were removed).
2. **`SystemBaselineSeeder` (always executes on startup):**
   - Verifies `CostCategories` count (`> 0`, logs warning if empty; does not insert categories).
   - If `dbo.AppUsers` is empty, creates `admin@profitics.local` (`Role = Admin`, `MustChangePassword = true`) using `AUTH_DEFAULT_ADMIN_PASSWORD`, then `Auth:DefaultAdminPassword`, then fallback `"Admin123!"`.
3. **`DemoDataSeeder` (`DemoMode:Enabled == true` only):**
   - Seeds 19 categorization rules (5 `SupplierNip`, 14 `ProductKeyword`), 19 synthetic `FA(2)`/`FA(3)` XML invoices (`999*` NIPs, 4 >5% price hikes), and 90-day synthetic GoPOS CSV sales when `Invoices` and `SalesRecords` are empty.
   - `DemoMode:Enabled` defaults to `false` across `appsettings.json`, `appsettings.Development.json`, and `docker-compose.yml` (overridden to `true` in `docker-compose.demo.yml`).

---

## 3. Docker, Azure Free-Tier Cloud & Photino Desktop Host

- **`Dockerfile`:** Defaults runtime image to `ASPNETCORE_ENVIRONMENT=Production` on port `8080`.
- **`docker-compose.yml`:** Services `mssql`, `azurite`, `web` (port `8080`, `ASPNETCORE_ENVIRONMENT=Development`, `Hangfire__Enabled=true`, `Swagger__Enabled=true`, `DataProtection__Storage=FileSystem`, `dataprotection_keys:/app/keys`).
- **Azure Container Apps & SQL Auto-Resume (`infra/main.bicep`, `docs/AZURE_DEPLOYMENT.md`):**
  - Provisions `rg-profitics-prod` (`austriaeast`): `StorageV2` (`Standard_LRS`), Azure SQL Serverless Free Offer (`GP_S_Gen5_1`, `autoPauseDelay: 15`, `useFreeLimit: true`, `AutoPause`), Log Analytics, and Container App `ca-profitics-web` (`0.25 vCPU`, `0.5 GiB`, `minReplicas: 0`, `maxReplicas: 1`, `Hangfire__Enabled=false`, `Swagger__Enabled=false`, `DataProtection__Storage=Database`).
  - Liveness/Readiness/Startup ACA probes target DB-free `GET /health` exclusively; `GET /health/ready` performs diagnostic SQL check.
  - EF Core `EnableRetryOnFailure(6, 15s)` + Polly `SqlTransientRetryHelper` (`AnalyticsReadRepository`, `InitializeDatabaseAsync`) handle Serverless auto-resume (`40613`, `-2`, etc.).
  - GitHub Actions: `.github/workflows/deploy-azure.yml` (`AZURE_CREDENTIALS` -> GHCR push -> `ca-profitics-web`) and `.github/workflows/ksef-cron.yml` (2× daily `0 7,19 * * *` -> `POST /api/cron/daily-sync`).
- **`Profitics.Desktop` (`Photino.NET 3.2.3`):**
  - Boots `ProfiticsWebAppBuilder.BuildWebApp` with `Storage:Provider = "LocalFileSystem"` and `DataProtection:Storage = "FileSystem"` on `http://127.0.0.1:0`.
  - Runs `InitializeDatabaseAsync`, opens 1400x900 native window, and performs `app.StopAsync(5s)` + `app.DisposeAsync()` on close.

---

## 4. Baseline Requirements (`REQ-STOR-*`, `REQ-SEED-*`, `REQ-DESK-*`, `REQ-AZURE-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-STOR-01` | Switchable `IBlobStorageService` (`Azurite` / `AzureBlob` vs `LocalFileSystem`) with path-traversal protection. | `AzuriteBlobStorageService.cs`, `LocalFileSystemBlobStorageService.cs` |
| `REQ-SEED-01` | Clean startup (`DemoMode:Enabled=false`) creates zero invoices/sales/categorization rules and seeds default admin with `MustChangePassword=true`. | `SystemBaselineSeeder.cs`, `DemoDataSeeder.cs` |
| `REQ-DESK-01` | Photino desktop host runs `Profitics.Web` in-process on ephemeral localhost port with local filesystem storage and graceful shutdown. | `src/Profitics.Desktop/Program.cs` |
| `REQ-AZURE-01..06` | Azure Free-Tier readiness: optional Hangfire & Swagger (`_Layout.cshtml` link hiding), SQL `DataProtectionKeys`, EF/Dapper/startup SQL auto-resume retry, `POST /api/cron/daily-sync`, `UseForwardedHeaders`, DB-free `/health` vs `/health/ready`, Bicep IaC, GitHub Actions & deployment guide. | `ProfiticsWebAppBuilder.cs`, `AppDbContext.cs`, `SqlTransientRetryHelper.cs`, `CronApiController.cs`, `infra/main.bicep`, `.github/workflows/*`, `docs/AZURE_DEPLOYMENT.md` |

---

## 5. Known Technical Debt / Audited Gaps

1. **Broken `.env.example` <-> `docker-compose.yml` env var mapping:** `docker-compose.yml` reads `${DEMO_MODE_ENABLED:-false}` and `${KSEF_MODE:-Local}`, whereas `.env.example` defines `DemoMode__Enabled` and `Ksef__Mode` (and omits `DataProtection__KeyRingPath`).
2. **Committed dev fallback SQL password:** `Profitics_Dev!2026` appears as fallback in `appsettings.json`, `ProfiticsWebAppBuilder.cs`, `docker-compose.yml`, and `.env.example` (never used in `infra/main.bicep`, which requires explicit `@secure()` parameters).
3. **`LocalFileSystemBlobStorageService` edge cases:** Line 121 prefix check lacks a trailing `Path.DirectorySeparatorChar`; `SanitizeSegment` performs single-pass `Replace("..", "")`; rejects 0-byte uploads (unlike Azurite); returns relative path rather than URI; both storage providers return `Storage.UploadFailed` on `DownloadAsync` failures.
4. **Clean startup `SalesProductRules`:** 20 `SalesProductRules` remain EF-seeded on clean startup.
5. **Desktop polish gaps:** `Profitics.Desktop/Properties/launchSettings.json` has `launchBrowser: true`, `Program.cs` omits `UseStaticWebAssets()`, and `Profitics.Desktop.csproj` omits `<RollForward>Major</RollForward>`.
