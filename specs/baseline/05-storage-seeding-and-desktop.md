# Baseline 05 — Storage Abstraction, Seeding, Docker & Desktop Host

- **Baseline Status:** Synchronized with code (`2026-12-07`)
- **Key Files:** `AzuriteBlobStorageService.cs`, `LocalFileSystemBlobStorageService.cs`, `StorageOptions.cs`, `SystemBaselineSeeder.cs`, `DemoDataSeeder.cs`, `SyntheticKsefXmlGenerator.cs`, `SyntheticGoPosCsvGenerator.cs`, `Profitics.Desktop/Program.cs`, `docker-compose.yml`, `docker-compose.demo.yml`, `Dockerfile`, `.env.example`

---

## 1. Blob Storage Abstraction (`IBlobStorageService`)

Selected in `KsefStorageModuleExtensions.cs` via `Storage:Provider`:
- **`"LocalFileSystem"` (case-insensitive):** Registers `LocalFileSystemBlobStorageService` storing artifacts under `Storage:LocalBasePath` (default `%LocalApplicationData%/Profitics/storage`). Enforces `SanitizeSegment` and `Path.GetFullPath` containment checks.
- **Any other value (default `"Azurite"`):** Registers `AzuriteBlobStorageService` backed by `BlobServiceClient` (`ConnectionStrings:BlobStorage`, fallback `UseDevelopmentStorage=true`).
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

## 3. Docker & Photino Desktop Host

- **`docker-compose.yml`:** Services `mssql` (`mcr.microsoft.com/mssql/server:2022-latest`), `azurite` (`mcr.microsoft.com/azure-storage/azurite:latest`), `web` (port `8080`, `dataprotection_keys:/app/keys`).
- **`Profitics.Desktop` (`Photino.NET 3.2.3`):**
  - Boots `ProfiticsWebAppBuilder.BuildWebApp` with `Storage:Provider = "LocalFileSystem"` on `http://127.0.0.1:0`.
  - Runs `InitializeDatabaseAsync`, opens 1400x900 native window, and performs `app.StopAsync(5s)` + `app.DisposeAsync()` on close.

---

## 4. Baseline Requirements (`REQ-STOR-*`, `REQ-SEED-*`, `REQ-DESK-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-STOR-01` | Switchable `IBlobStorageService` (`Azurite` vs `LocalFileSystem`) with path-traversal protection. | `AzuriteBlobStorageService.cs`, `LocalFileSystemBlobStorageService.cs` |
| `REQ-SEED-01` | Clean startup (`DemoMode:Enabled=false`) creates zero invoices/sales/categorization rules and seeds default admin with `MustChangePassword=true`. | `SystemBaselineSeeder.cs`, `DemoDataSeeder.cs` |
| `REQ-DESK-01` | Photino desktop host runs `Profitics.Web` in-process on ephemeral localhost port with local filesystem storage and graceful shutdown. | `src/Profitics.Desktop/Program.cs` |

---

## 5. Known Technical Debt / Audited Gaps

1. **Broken `.env.example` <-> `docker-compose.yml` env var mapping:** `docker-compose.yml` reads `${DEMO_MODE_ENABLED:-false}` and `${KSEF_MODE:-Local}`, whereas `.env.example` defines `DemoMode__Enabled` and `Ksef__Mode` (and omits `DataProtection__KeyRingPath`).
2. **Container runtime environment:** `Dockerfile` and `docker-compose.yml` both set `ASPNETCORE_ENVIRONMENT=Development` in the runtime image.
3. **Committed dev fallback SQL password:** `Profitics_Dev!2026` appears as fallback in `appsettings.json`, `ProfiticsWebAppBuilder.cs`, `docker-compose.yml`, and `.env.example`.
4. **`LocalFileSystemBlobStorageService` edge cases:** Line 121 prefix check lacks a trailing `Path.DirectorySeparatorChar`; `SanitizeSegment` performs single-pass `Replace("..", "")`; rejects 0-byte uploads (unlike Azurite); returns relative path rather than URI; both storage providers return `Storage.UploadFailed` on `DownloadAsync` failures.
5. **Clean startup `SalesProductRules`:** 20 `SalesProductRules` remain EF-seeded on clean startup.
6. **Desktop polish gaps:** `Profitics.Desktop/Properties/launchSettings.json` has `launchBrowser: true`, `Program.cs` omits `UseStaticWebAssets()`, and `Profitics.Desktop.csproj` omits `<RollForward>Major</RollForward>`.
