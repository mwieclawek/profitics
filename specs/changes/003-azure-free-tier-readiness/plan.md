# Implementation Plan: `003-azure-free-tier-readiness`

- **Change ID:** `003-azure-free-tier-readiness`
- **Specification:** [`specs/changes/003-azure-free-tier-readiness/spec.md`](spec.md)
- **Constitutional Alignment:** Verified against [`specs/CONSTITUTION.md`](../../CONSTITUTION.md)

---

## 1. Architecture Overview

```mermaid
flowchart LR
    GHA["GitHub Actions<br/>(ksef-cron.yml 2x/day)"] -->|POST /api/cron/daily-sync<br/>X-Cron-Secret| ACA["Azure Container App<br/>minReplicas: 0, maxReplicas: 1<br/>ForwardedHeaders + /health (DB-free)"]
    ACA -->|EF Core + Polly Retry| SQL["Azure SQL Serverless Free Offer<br/>Auto-Pause 15 min + dbo.DataProtectionKeys"]
    ACA -->|AzureBlob / BlobServiceClient| BLOB["Azure Blob Storage<br/>Standard_LRS"]
    LOCAL["Local Docker Compose / Desktop<br/>Hangfire:Enabled=true + Azurite"] -. preserved .- ACA
```

---

## 2. Layer-by-Layer Design

### 2.1 `Profitics.Domain`
- No schema-breaking changes; no external dependencies added (`CONSTITUTION.md` compliance).

### 2.2 `Profitics.Application`
- **[`src/Profitics.Application/Common/Models/InvoiceImportModels.cs`](../../../src/Profitics.Application/Common/Models/InvoiceImportModels.cs):**
  - Add `CronDailySyncResultDto`:
    `bool KsefExecuted, bool KsefSkipped, string? KsefSkipReason, SyncStatus? KsefStatus, int KsefFetchedCount, int KsefImportedCount, int KsefSkippedDuplicateCount, int KsefFailedCount, int OverdueTransitionedCount, string? KsefErrorMessage`.
- **[`src/Profitics.Application/Common/Interfaces/IKsefAndStoragePorts.cs`](../../../src/Profitics.Application/Common/Interfaces/IKsefAndStoragePorts.cs):**
  - Add `Task<Result<KsefSyncResultDto?>> RunIncrementalSyncNowAsync(CancellationToken cancellationToken = default);` to `IKsefSyncCoordinator` (returns `Result.Success<KsefSyncResultDto?>(null)` when KSeF is not configured, `DomainErrors.KsefApi.SyncAlreadyRunning` (`409`) when single-flight lock or active DB run is held, or `KsefSyncResultDto` after synchronous execution finishes).
- **[`src/Profitics.Application/Common/Requests/InvoiceImportRequests.cs`](../../../src/Profitics.Application/Common/Requests/InvoiceImportRequests.cs) & `RunDailyCronSyncCommandHandler.cs`:**
  - Add `RunDailyCronSyncCommand : ICommand<CronDailySyncResultDto>` orchestrating `IKsefSyncCoordinator.RunIncrementalSyncNowAsync(cancellationToken)` and `ICommandHandler<RefreshOverdueInvoicesCommand, int>`. If KSeF returns `SyncAlreadyRunning` (`409`), propagate `409 Conflict` immediately; otherwise execute `RefreshOverdueInvoicesCommand` and return aggregated `CronDailySyncResultDto`.

### 2.3 `Profitics.Infrastructure`
- **NuGet Packages (`src/Profitics.Infrastructure/Profitics.Infrastructure.csproj`):**
  - Add `<PackageReference Include="Microsoft.AspNetCore.DataProtection.EntityFrameworkCore" Version="8.0.11" />`.
  - Add `<PackageReference Include="Polly" Version="8.5.0" />` (or use `Polly` already transitively available via `Microsoft.Extensions.Http.Resilience` 8.10.0 — reference explicitly in `.csproj` if needed for clean direct `ResiliencePipeline` usage).
- **Persistence & Data Protection (`AppDbContext` + Migration):**
  - [`src/Profitics.Infrastructure/Persistence/AppDbContext.cs`](../../../src/Profitics.Infrastructure/Persistence/AppDbContext.cs): implement `IDataProtectionKeyContext` and add `public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();`.
  - Generate EF Core migration `AddDataProtectionKeys` (`dotnet ef migrations add AddDataProtectionKeys --project src/Profitics.Infrastructure --startup-project src/Profitics.Web`) creating `dbo.DataProtectionKeys`.
- **SQL Auto-Resume Resilience:**
  - Create `src/Profitics.Infrastructure/Persistence/SqlTransientRetryHelper.cs`:
    - Recognizes transient SQL error numbers (`40613`, `40197`, `40501`, `40540`, `40615`, `49918`, `49919`, `49920`, `10928`, `10929`, `10053`, `10054`, `10060`, `40143`, `233`, `64`, `-2`) including wrapped inner `SqlException`s.
    - Exposes Polly `ResiliencePipeline` helper (`ExecuteAsync`) with exponential backoff + jitter (6 attempts, initial 1s delay capped 15s) for async database initialization & Dapper queries.
  - Update [`src/Profitics.Infrastructure/Analytics/AnalyticsReadRepository.cs`](../../../src/Profitics.Infrastructure/Analytics/AnalyticsReadRepository.cs) to open connections and execute its 4 Dapper queries via `SqlTransientRetryHelper` (`OpenAsync` + `QueryAsync` / `QuerySingleOrDefaultAsync` inside Polly retry).
- **Synchronous Cron KSeF Run (`KsefSyncCoordinator.RunIncrementalSyncNowAsync`):**
  - Reuse `_singleFlightLock`, `CleanupStaleRunsAsync`, and DB active-run check:
    - If KSeF is not configured (`config is null || (ConnectionStatus == NotConfigured && !HasStoredCredentials)`), return `Result.Success<KsefSyncResultDto?>(null)`.
    - Acquire `_singleFlightLock.WaitAsync(0, cancellationToken)` (`409` if busy).
    - Check `GetActiveAsync` (`409` if active), create `KsefSyncLog`, update live snapshot & `linkedCts`, and synchronously `await engine.ExecuteRunAsync(...)` (with full `try / catch / finally` and heartbeat support) before returning `Result.Success<KsefSyncResultDto?>(result)`.
- **Blob Storage (`KsefStorageModuleExtensions.cs` & `AzuriteBlobStorageService.cs`):**
  - Confirm `Storage:Provider = "AzureBlob"` and `"Azurite"` both construct `BlobServiceClient(blobConnectionString)` and `AzuriteBlobStorageService` (`CreateIfNotExistsAsync` per container on first upload/download). Rename class or keep `AzuriteBlobStorageService` compatible while documenting `"AzureBlob" | "Azurite"`.
- **Dependency Injection (`SecurityModuleExtensions.cs` / `KsefStorageModuleExtensions.cs`):**
  - Register `ICommandHandler<RunDailyCronSyncCommand, CronDailySyncResultDto>, RunDailyCronSyncCommandHandler`.

### 2.4 `Profitics.Web` (API, Host, Views & Container Config)
- **Host & Pipeline ([`ProfiticsWebAppBuilder.cs`](../../../src/Profitics.Web/ProfiticsWebAppBuilder.cs)):**
  - `ConfigureDataProtection`: read `DataProtection:Storage` (`"Database"` default, case-insensitive). When `"FileSystem"`, keep `PersistKeysToFileSystem(keyRingPath)` (used by Desktop & isolated tests); otherwise call `.AddDataProtection().SetApplicationName("Profitics").PersistKeysToDbContext<AppDbContext>()`.
  - `ConfigureDatabaseAndModules`: pass `sql => { sql.MigrationsAssembly(...); sql.EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: TimeSpan.FromSeconds(15), errorNumbersToAdd: null); sql.CommandTimeout(60); }` to `UseSqlServer`.
  - `InitializeDatabaseAsync`: wrap `MigrateAsync`, `SystemBaselineSeeder.SeedAsync`, and `DemoDataSeeder.SeedAsync` inside `SqlTransientRetryHelper.ExecuteAsync(...)` so cold-started Azure SQL auto-resume succeeds cleanly.
  - `ConfigureWebAndSwagger`: split `AddHealthChecks()` cleanly — map `GET /health` with zero checks (`HealthCheckOptions { Predicate = _ => false }`, anonymous, 0 SQL queries!) and `GET /health/ready` (`Predicate = check => check.Tags.Contains("ready")`) carrying `DatabaseHealthCheck`!
  - `ConfigurePipeline`: apply `UseForwardedHeaders` before `UseHttpsRedirection`/routing when `ForwardedHeaders:Enabled` is `true` (default `true` outside explicit disable, clearing `KnownNetworks` and `KnownProxies` for container ingress). Optionally gate `/swagger` via `Swagger:Enabled` (per Decision #3).
- **Views & Cron API:**
  - [`src/Profitics.Web/Views/Shared/_Layout.cshtml`](../../../src/Profitics.Web/Views/Shared/_Layout.cshtml): inject `@inject IConfiguration Configuration` and hide `<a href="/hangfire" ...>` when `!Configuration.GetValue("Hangfire:Enabled", true)`.
  - Create `src/Profitics.Web/Api/CronApiController.cs` (`[Route("api/cron")]`, `[AllowAnonymous]`):
    - `[HttpPost("daily-sync")]`: reads `Cron:ApiKey`; returns `503` ProblemDetails if empty; checks `X-Cron-Secret` header using SHA-256 + `CryptographicOperations.FixedTimeEquals`; delegates to `ICommandHandler<RunDailyCronSyncCommand, CronDailySyncResultDto>` returning `200 OK` or `409 Conflict` (`ProblemDetails`).
- **Config & Container Files:**
  - `src/Profitics.Web/appsettings.json`: add `"DataProtection": { "Storage": "Database", "KeyRingPath": "" }`, `"ForwardedHeaders": { "Enabled": false }`, `"Cron": { "ApiKey": "" }`.
  - `Dockerfile`: switch default `ASPNETCORE_ENVIRONMENT=Production` (per Decision #1).
  - `docker-compose.yml`: explicitly set `ASPNETCORE_ENVIRONMENT: "Development"`, `Hangfire__Enabled: "true"`, `DataProtection__Storage: "FileSystem"` (or `"Database"` — keeping volume `/app/keys` or SQL keys working cleanly).
  - `src/Profitics.Desktop/Program.cs`: explicitly keep `"DataProtection:Storage"] = "FileSystem"` & `"Hangfire:Enabled"] = "false"` (or existing desktop behavior preserved cleanly).

### 2.5 Azure Infrastructure, Workflows & Docs (Wave 3)
- `infra/main.bicep`: Azure Resource Group deployment for Storage Account (`Standard_LRS`), SQL Server + Serverless `GP_S_Gen5_1` DB (`useFreeLimit: true`, `freeLimitExhaustionBehavior: 'AutoPause'`, `autoPauseDelay: 15`, firewall rule allowing Azure services), Log Analytics + Container Apps Managed Environment + Container App (`0.25 vCPU`, `0.5Gi`, `minReplicas: 0`, `maxReplicas: 1`, `ghcr.io` image, secrets for SQL conn, Blob conn, Cron key, admin password).
- `.github/workflows/deploy-azure.yml`: build/push Docker image to `ghcr.io`, update Container App revision.
- `.github/workflows/ksef-cron.yml`: `schedule` (`0 7,19 * * *`) + `workflow_dispatch`, calling `curl --fail-with-body --max-time 300 -X POST -H "X-Cron-Secret: ..."` on `${{ secrets.PROFITICS_URL }}/api/cron/daily-sync`.
- `docs/AZURE_DEPLOYMENT.md`: concise Polish/English operator guide for free-tier provisioning, SQL Free Offer `Auto-pause` portal check, GitHub Secrets, and initial deploy.

---

## 3. Security, Concurrency & Compatibility

- **Constant-Time Cron Secret Verification:** Hash both configured `Cron:ApiKey` and incoming `X-Cron-Secret` with `SHA256.HashData(Encoding.UTF8.GetBytes(...))` before `CryptographicOperations.FixedTimeEquals` (eliminates length side-channels). Never log `Cron:ApiKey` or header values.
- **No EF Core Transaction Conflicts:** Confirmed zero manual `BeginTransaction` calls exist in `src/`; document `CreateExecutionStrategy()` rule in `specs/CONSTITUTION.md` / `02` baseline if future changes add manual transactions.
- **Test Isolation (`ProfiticsWebFactory`):** Integration tests set `DataProtection:Storage = "FileSystem"` by default for fast isolated ephemeral rings, while `003` integration tests explicitly enable `DataProtection:Storage = "Database"` to verify SQL key persistence across recycled hosts.
