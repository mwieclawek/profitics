# Change Specification: `003-azure-free-tier-readiness`

- **Change ID:** `003-azure-free-tier-readiness`
- **Workflow:** `sdd-feature`
- **Status:** `DONE`
- **Domain:** `Storage`, `Auth`, `KSeF`, `Analytics`, `Desktop`
- **Author:** `Antigravity`
- **Date:** `2026-12-09`
- **Baseline References:** [`specs/baseline/01-auth-and-security.md`](../../baseline/01-auth-and-security.md), [`specs/baseline/02-ksef-and-ingestion.md`](../../baseline/02-ksef-and-ingestion.md), [`specs/baseline/04-sales-and-analytics.md`](../../baseline/04-sales-and-analytics.md), [`specs/baseline/05-storage-seeding-and-desktop.md`](../../baseline/05-storage-seeding-and-desktop.md)

---

## 1. Problem Statement & Business Context

Profitics currently runs locally via `docker-compose.yml` (MS SQL Server 2022 + Azurite + Hangfire polling every 15s + local filesystem Data Protection volume `/app/keys`). Deploying Profitics for **free** in **Microsoft Azure** (Azure Container Apps scale-to-zero + Azure SQL Database Serverless Free Offer with 15-minute auto-pause + Azure Storage Account Blob Storage + GitHub Actions `ghcr.io` & external cron) fails without targeted cloud readiness changes:

1. **Continuous SQL Wake-Ups Prevent Azure SQL Auto-Pause:**
   - Hangfire (`QueuePollInterval = 15s`) and the current `GET /health` check ([`DatabaseHealthCheck`](../../../src/Profitics.Web/ProfiticsWebAppBuilder.cs#L318-L343)) query SQL Server continuously, keeping Azure SQL awake 24/7 and exhausting the monthly free vCore/second budget immediately.
   - `_Layout.cshtml` always renders the `Hangfire` nav link regardless of `Hangfire:Enabled`.
2. **Ephemeral Container Key Loss (`PersistKeysToFileSystem`):**
   - `ConfigureDataProtection` writes keys to local disk; Container Apps scale-to-zero/redeployments lose keys, breaking cookie sessions and rendering encrypted KSeF tokens/passwords in `dbo.KsefConfigurations` undecryptable.
3. **Cold-Start / Auto-Resume SQL Transient Errors (`40613`, `-2`, etc.):**
   - Neither EF Core (`UseSqlServer` lacks `EnableRetryOnFailure`), Dapper (`DapperSqlConnectionFactory` / `AnalyticsReadRepository`), nor startup initialization (`MigrateAsync` / `SystemBaselineSeeder`) retries transient Azure SQL Serverless wake-up errors.
4. **No Synchronous Cron Endpoint for Scale-to-Zero Containers:**
   - Asynchronous enqueueing (`Channel<T>`) allows HTTP callers to return early (`202 Accepted`), letting Container Apps scale down/freeze CPU before KSeF sync & overdue invoice refresh finish.
5. **Reverse Proxy & IaC/CI-CD Readiness:**
   - `UseForwardedHeaders` is not configured for Azure Container Apps TLS termination, `Dockerfile` sets `ASPNETCORE_ENVIRONMENT=Development`, and there is no Bicep IaC, GitHub Actions CI/CD/cron workflows, or deployment guide.

### Verified Codebase Background-SQL Audit
- **Hangfire (`ProfiticsWebAppBuilder.cs:79, 247`):** Only periodic SQL poller (`QueuePollInterval = 15s`, `ksef-sync-job`, `overdue-invoices-job`). `Hangfire:Enabled` already exists (`true` default) and `HangfireKsefScheduleUpdater` checks `if (recurringJobManager is null) return;`, while `_Layout.cshtml:78-80` unconditionally links `/hangfire`.
- **`KsefSyncBackgroundWorker` (`KsefSyncBackgroundWorker.cs:32-40`):** Only `IHostedService`/`BackgroundService` in `src/`; queries DB **once** at startup (`RecoverUnfinishedRunsAsync`) and blocks solely on in-memory `Channel<KsefSyncWorkItem>` with zero SQL polling when idle.
- **No hidden timers:** Zero `PeriodicTimer` or other `BackgroundService` instances exist in `src/`.
- **SQL Healthcheck Trap (`ProfiticsWebAppBuilder.cs:241-242, 310`):** `GET /health` runs `_dbContext.Database.CanConnectAsync()` on every HTTP probe — must become DB-free liveness (`GET /health/ready` for DB checks).
- **Explicit Transactions:** Zero `BeginTransaction` calls exist across `src/`, making EF Core `EnableRetryOnFailure` immediately compatible.
- **Blob Storage:** `AzuriteBlobStorageService` already uses standard `Azure.Storage.Blobs.BlobServiceClient` with idempotent `CreateIfNotExistsAsync(PublicAccessType.None)` and works directly with Azure Storage Account connection strings.

---

## 2. Scope

### In Scope
- `Hangfire:Enabled` (`true` local default, `false` cloud): conditionally disable Hangfire server/dashboard/jobs and hide `_Layout.cshtml` `Hangfire` nav link while retaining local Docker Compose (`Hangfire__Enabled=true`) and Desktop support.
- `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` + `IDataProtectionKeyContext` on `AppDbContext` + EF Core migration `AddDataProtectionKeys` + configurable `DataProtection:Storage = "Database" | "FileSystem"` (default `"Database"`).
- Azure SQL transient fault resilience (`EnableRetryOnFailure(6, 15s)` in EF Core, Polly retry on Dapper queries, Polly retry on startup `InitializeDatabaseAsync`).
- Synchronous `POST /api/cron/daily-sync` secured by constant-time `X-Cron-Secret` (`Cron:ApiKey`, `503` when unconfigured, `401` when unauthorized), running incremental KSeF sync (`409` on active single-flight lock; skip safely if KSeF unconfigured) + `RefreshOverdueInvoicesCommand`.
- `UseForwardedHeaders` (`XForwardedFor | XForwardedProto`), DB-free `GET /health` liveness + `GET /health/ready` DB readiness, explicit `"AzureBlob"` storage provider recognition alongside `"Azurite"`.
- Azure Free-Tier deployment templates: `infra/main.bicep`, `.github/workflows/deploy-azure.yml`, `.github/workflows/ksef-cron.yml`, `docs/AZURE_DEPLOYMENT.md`, plus `appsettings.json` / `docker-compose.yml` / `Dockerfile` updates.

### Out of Scope
- Managed Identity (Passwordless SQL/Blob via `DefaultAzureCredential`) — SQL connection string + Storage connection string stored as Container App secrets are used for simplicity and portability.
- Multi-replica distributed locking across multiple Container App instances (`maxReplicas: 1` avoids split-brain).
- Rewriting `AzuriteBlobStorageService` class internals beyond ensuring `"AzureBlob"` provider support and docs (unless rename is preferred without breaking existing references).

---

## 3. Requirements (`REQ-AZURE-<NR>`)

| ID | Type | Priority | Requirement Summary |
| :--- | :--- | :--- | :--- |
| `REQ-AZURE-01` | Functional | Must | Make Hangfire strictly optional via `Hangfire:Enabled` (`true` local default, `false` on Azure): skip `AddHangfire`, `AddHangfireServer`, `MapHangfireDashboard`, and recurring jobs when `false`; hide `_Layout.cshtml` `Hangfire` button; keep `KsefSyncBackgroundWorker` free of idle SQL polling. |
| `REQ-AZURE-02` | Security / Persistence | Must | Persist ASP.NET Core Data Protection keys in MS SQL (`dbo.DataProtectionKeys` via `IDataProtectionKeyContext` and EF Core migration `AddDataProtectionKeys`) when `DataProtection:Storage == "Database"` (default), supporting `"FileSystem"` override for isolated tests/local fallback. |
| `REQ-AZURE-03` | Reliability | Must | Configure EF Core `EnableRetryOnFailure(6, 15s)` and add Polly transient SQL retry (`40613`, `40197`, `40501`, `40540`, `40615`, `49918`, `49919`, `49920`, `10928`, `10929`, `10053`, `10054`, `10060`, `40143`, `233`, `64`, `-2`) for Dapper analytical queries and `InitializeDatabaseAsync` startup migrations/seeding. |
| `REQ-AZURE-04` | Functional / Security | Must | Expose `POST /api/cron/daily-sync` (`[AllowAnonymous]` vs cookie auth, requiring `X-Cron-Secret` verified in constant time via `CryptographicOperations.FixedTimeEquals` against `Cron:ApiKey`; `503` if unconfigured, `401` if invalid) executing KSeF incremental sync synchronously under `SemaphoreSlim(1,1)` (`409` if busy, non-error skip if KSeF unconfigured) followed by `RefreshOverdueInvoicesCommand`, returning `200 OK` JSON summary. |
| `REQ-AZURE-05` | Operations / Security | Must | Configure `UseForwardedHeaders` (`XForwardedFor \| XForwardedProto`) for reverse-proxy TLS termination; make `GET /health` DB-free liveness (`200 Healthy` without touching SQL Server) and expose `GET /health/ready` for SQL readiness; ensure `Storage:Provider = "AzureBlob" \| "Azurite"` works cleanly with Azure Storage Account connection strings. |
| `REQ-AZURE-06` | DevOps / IaC | Must | Deliver `infra/main.bicep` (Azure Storage `Standard_LRS`, Azure SQL Serverless Free Offer `autoPauseDelay: 15`, Container Apps `0.25 vCPU` / `0.5Gi`, `minReplicas: 0`, `maxReplicas: 1`), `.github/workflows/deploy-azure.yml`, `.github/workflows/ksef-cron.yml` (2×/day + `workflow_dispatch`, 300s timeout), and `docs/AZURE_DEPLOYMENT.md`. |

---

## 4. Detailed Acceptance Criteria (Given / When / Then)

### `REQ-AZURE-01`: Optional Hangfire & Zero Idle SQL Polling
- **Given** `Hangfire:Enabled = false`
- **When** the web application boots (`BuildWebApp` + `InitializeDatabaseAsync`)
- **Then** no Hangfire hosted server, dashboard route (`/hangfire` returns `404`), `IBackgroundJobClient`, or `IRecurringJobManager` is registered; authenticated HTML omits the `Hangfire` nav link; `KsefSyncBackgroundWorker` performs startup recovery once and awaits `Channel<KsefSyncWorkItem>` without querying SQL in a loop.

### `REQ-AZURE-02`: SQL-Persisted Data Protection Keys
- **Given** `DataProtection:Storage = "Database"` (or omitted, defaulting to `"Database"`)
- **When** host instance #1 protects a secret (or signs in) and writes a key to `dbo.DataProtectionKeys`, and a fresh host instance #2 without any shared local filesystem boots against the same database
- **Then** host instance #2 successfully decrypts secrets encrypted by host instance #1.

### `REQ-AZURE-03`: Azure SQL Auto-Resume Resilience
- **Given** SQL Server returns a transient auto-resume `SqlException` (e.g., error `40613` database unavailable/resuming or `-2` timeout) on first attempt(s), followed by recovery
- **When** EF Core `UseSqlServer`, Dapper `AnalyticsReadRepository`, or `InitializeDatabaseAsync` executes
- **Then** transient retries succeed transparently without failing startup or returning `500`, whereas non-transient SQL errors (e.g. `2627`, `547`, `18456` login failure) fail fast without wasted retries.

### `REQ-AZURE-04`: Synchronous `POST /api/cron/daily-sync`
- **Given** `Cron:ApiKey` is configured and `X-Cron-Secret` matches in constant time
- **When** `POST /api/cron/daily-sync` is invoked without auth cookies
- **Then** it acquires the single-flight lock synchronously (`await`ing KSeF incremental sync or skipping with `KsefSkipped = true` if unconfigured, and `await`ing `RefreshOverdueInvoicesCommand`) and returns `200 OK` with `CronDailySyncResultDto` (`KsefExecuted`, `KsefSkipped`, `KsefSkipReason`, `KsefStatus`, `KsefFetchedCount`, `KsefImportedCount`, `KsefSkippedDuplicateCount`, `KsefFailedCount`, `OverdueTransitionedCount`).
- **And When** `Cron:ApiKey` is empty -> returns `503 Service Unavailable`; wrong/missing `X-Cron-Secret` -> `401 Unauthorized`; another KSeF sync is already active -> `409 Conflict`.

### `REQ-AZURE-05`: Reverse Proxy Headers, DB-Free `/health` & Azure Blob Support
- **Given** an Azure SQL connection string points to an unreachable/sleeping database and `ForwardedHeaders:Enabled = true`
- **When** `GET /health` is called with `X-Forwarded-Proto: https` and `X-Forwarded-For`
- **Then** `GET /health` immediately returns `200 Healthy` without opening any SQL connection, `HttpContext.Request.Scheme` reflects `https`, and `GET /health/ready` performs the SQL Server check.

### `REQ-AZURE-06`: Azure Free-Tier IaC, Workflows & Guide
- **Given** `infra/main.bicep`, `.github/workflows/deploy-azure.yml`, `.github/workflows/ksef-cron.yml`, and `docs/AZURE_DEPLOYMENT.md`
- **Then** Bicep provisions Storage Account (`Standard_LRS`), SQL Server + DB (`GP_S_Gen5_1`, `autoPauseDelay: 15`, `useFreeLimit: true`, `freeLimitExhaustionBehavior: 'AutoPause'`), Log Analytics + Container Apps Environment + Container App (`0.25 vCPU`, `0.5Gi`, `minReplicas: 0`, `maxReplicas: 1`, `Hangfire__Enabled=false`, `DataProtection__Storage=Database`, `ForwardedHeaders__Enabled=true`), CI deploys on `push` to `main`/`workflow_dispatch`, cron workflow triggers `POST /api/cron/daily-sync` twice daily with 300s timeout, and docs walk through setup cleanly.

---

## 5. Edge Cases & Error Semantics

| Scenario | Expected Handling / Error Code | HTTP Status (API) |
| :--- | :--- | :--- |
| `POST /api/cron/daily-sync` when `Cron:ApiKey` is empty/whitespace | Refuses execution safely (`Cron.NotConfigured`) | `503 Service Unavailable` |
| `POST /api/cron/daily-sync` with missing/mismatched `X-Cron-Secret` | Constant-time SHA-256 `FixedTimeEquals` mismatch (`Cron.Unauthorized`) | `401 Unauthorized` |
| `POST /api/cron/daily-sync` while manual backfill/polling holds lock | Returns `DomainErrors.KsefApi.SyncAlreadyRunning` | `409 Conflict` |
| `POST /api/cron/daily-sync` when KSeF not configured yet | Skips KSeF sync (`KsefSkipped = true`), still runs `RefreshOverdueInvoicesCommand` | `200 OK` |
| `POST /api/cron/daily-sync` when KSeF sync finishes with errors (`Failed` / `PartiallyFailed`) | Records counts/error in response and still refreshes overdue invoices | `200 OK` (or `500` only on unhandled infra failure) |
| `DataProtection:Storage = "Database"` on startup | EF Core migration creates `dbo.DataProtectionKeys` before cookie/KSeF decryption | N/A |

---

## 6. Open Decisions for Human Approval Gate

- [x] **Decision 1 (`Dockerfile` default `ASPNETCORE_ENVIRONMENT`):** Approved switching `Dockerfile` default to `Production`, keeping `ASPNETCORE_ENVIRONMENT: "Development"` explicitly in `docker-compose.yml`.
- [x] **Decision 2 (Liveness vs. Readiness Health Endpoints):** Approved DB-free `GET /health` liveness and `GET /health/ready` SQL readiness. All Azure Container Apps automatic probes (`Liveness`, `Readiness`, `Startup`) in `infra/main.bicep` MUST point exclusively to `GET /health`.
- [x] **Decision 3 (Swagger in Production):** Approved `Swagger:Enabled` flag (`true` in `Development`, `false` in `Production`). When `false`, hide the `Swagger API` link in `_Layout.cshtml` as well as disabling Swagger middleware.
- [x] **Decision 4 (`deploy-azure.yml` Azure Login Method):** Approved classic `AZURE_CREDENTIALS` service-principal JSON secret scoped to `rg-profitics-prod`, with exact names: Resource Group `rg-profitics-prod`, Container App `ca-profitics-web`, Region `austriaeast`, GitHub Secrets `AZURE_CREDENTIALS`, `CRON_API_KEY`, `PROFITICS_APP_URL`.
