# Task Breakdown: `003-azure-free-tier-readiness`

- **Change ID:** `003-azure-free-tier-readiness`
- **Workflow:** `sdd-feature`
- **Specification:** [`specs/changes/003-azure-free-tier-readiness/spec.md`](spec.md)
- **Plan:** [`specs/changes/003-azure-free-tier-readiness/plan.md`](plan.md)

---

## Wave Execution Rules
1. **HARD STOP GATE:** Do NOT begin Wave 1 until the user explicitly approves `spec.md`, `plan.md`, `tasks.md`, and `test-plan.md`.
2. Execute waves strictly in order (`Wave 1 -> Wave 2 -> Wave 3 -> Wave 4`).
3. Within a wave, each agent MUST modify **only** its assigned `Owned Paths`.
4. Never run `dotnet build` or `dotnet test` concurrently across agents; run builds sequentially at wave exit gates.

---

## Wave 1 — Application Contracts, Data Protection Migration & SQL Resilience (`Data & Resilience Agent`)
- **Owned Paths:** `src/Profitics.Application/**`, `src/Profitics.Infrastructure/**`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T1.1` | `REQ-AZURE-04` | Add `CronDailySyncResultDto`, `IKsefSyncCoordinator.RunIncrementalSyncNowAsync`, `RunDailyCronSyncCommand`, and `RunDailyCronSyncCommandHandler`. | `src/Profitics.Application/Common/Models/InvoiceImportModels.cs`, `src/Profitics.Application/Common/Interfaces/IKsefAndStoragePorts.cs`, `src/Profitics.Application/Common/Requests/InvoiceImportRequests.cs`, `src/Profitics.Application/Invoices/Import/RunDailyCronSyncCommandHandler.cs` |
| `T1.2` | `REQ-AZURE-02` | Add `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` (`8.0.11`) to `Profitics.Infrastructure.csproj`, implement `IDataProtectionKeyContext` (`DataProtectionKeys`) on `AppDbContext`, and generate EF Core migration `AddDataProtectionKeys`. | `src/Profitics.Infrastructure/Profitics.Infrastructure.csproj`, `src/Profitics.Infrastructure/Persistence/AppDbContext.cs`, `src/Profitics.Infrastructure/Persistence/Migrations/**` |
| `T1.3` | `REQ-AZURE-03` | Create `SqlTransientRetryHelper` (transient SQL error classifier + Polly exponential backoff pipeline) and apply it in `AnalyticsReadRepository` (for Dapper `SqlConnection.OpenAsync` + query execution). | `src/Profitics.Infrastructure/Persistence/SqlTransientRetryHelper.cs`, `src/Profitics.Infrastructure/Analytics/AnalyticsReadRepository.cs` |
| `T1.4` | `REQ-AZURE-04`, `REQ-AZURE-05` | Implement `KsefSyncCoordinator.RunIncrementalSyncNowAsync` (synchronous incremental sync sharing `_singleFlightLock`), verify `AzuriteBlobStorageService` + `KsefStorageModuleExtensions` support `"AzureBlob"` alongside `"Azurite"`, and register `RunDailyCronSyncCommandHandler`. | `src/Profitics.Infrastructure/Ksef/KsefSyncCoordinator.cs`, `src/Profitics.Infrastructure/Storage/AzuriteBlobStorageService.cs`, `src/Profitics.Infrastructure/KsefStorageModuleExtensions.cs` |

---

## Wave 2 — Web Host, Cron API, UI & Container Configuration (`Web & Cloud Host Agent`)
- **Owned Paths:** `src/Profitics.Web/**`, `src/Profitics.Desktop/**`, `Dockerfile`, `docker-compose.yml`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T2.1` | `REQ-AZURE-01`, `REQ-AZURE-02`, `REQ-AZURE-03`, `REQ-AZURE-05` | Update `ProfiticsWebAppBuilder`: switchable `DataProtection:Storage` (`Database` vs `FileSystem`), `EnableRetryOnFailure(6, 15s)` in `UseSqlServer`, `SqlTransientRetryHelper` around `InitializeDatabaseAsync`, `UseForwardedHeaders`, DB-free `GET /health` + `GET /health/ready`, and conditional `/swagger` setting (per approval). | `src/Profitics.Web/ProfiticsWebAppBuilder.cs`, `src/Profitics.Web/appsettings.json`, `src/Profitics.Desktop/Program.cs` |
| `T2.2` | `REQ-AZURE-01`, `REQ-AZURE-04` | Add `CronApiController` (`POST /api/cron/daily-sync` with constant-time `X-Cron-Secret` validation + `503`/`401`/`409`/`200`) and hide the `Hangfire` nav link in `_Layout.cshtml` when `Hangfire:Enabled == false`. | `src/Profitics.Web/Api/CronApiController.cs`, `src/Profitics.Web/Views/Shared/_Layout.cshtml` |
| `T2.3` | `REQ-AZURE-01`, `REQ-AZURE-05` | Update `Dockerfile` (`ASPNETCORE_ENVIRONMENT=Production` per approval) and `docker-compose.yml` (explicit `Hangfire__Enabled: "true"`, `ASPNETCORE_ENVIRONMENT: "Development"`, `DataProtection__Storage: "FileSystem"`). | `Dockerfile`, `docker-compose.yml` |

---

## Wave 3 — Azure Infrastructure IaC, CI/CD & Documentation (`Cloud DevOps Agent`)
- **Owned Paths:** `infra/**`, `.github/workflows/**`, `docs/**`
- **Exit Gate:** Bicep & YAML syntax checks succeed cleanly (`az bicep build` if installed).

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T3.1` | `REQ-AZURE-06` | Author `infra/main.bicep` (Storage `Standard_LRS`, Azure SQL Server + Serverless Free Offer DB `autoPauseDelay: 15`, Log Analytics, ACA Environment + Container App `0.25 vCPU` / `0.5Gi`, `minReplicas: 0`, `maxReplicas: 1`, `ghcr.io` image, secrets). | `infra/main.bicep` |
| `T3.2` | `REQ-AZURE-06` | Author `.github/workflows/deploy-azure.yml` (build/push Docker image to `ghcr.io` + update ACA revision) and `.github/workflows/ksef-cron.yml` (`schedule` 2×/day + `workflow_dispatch`, 300s `curl` to `POST /api/cron/daily-sync`). | `.github/workflows/deploy-azure.yml`, `.github/workflows/ksef-cron.yml` |
| `T3.3` | `REQ-AZURE-06` | Author `docs/AZURE_DEPLOYMENT.md` covering Free Offer SQL auto-pause setup, Bicep deployment, GitHub Secrets, and operational verification. | `docs/AZURE_DEPLOYMENT.md` |

---

## Wave 4 — Tests, Verification & Baseline Sync (`QA & SDD Compliance Agent`)
- **Owned Paths:** `tests/**`, `specs/**`
- **Exit Gate:** `dotnet build` + `dotnet test` 100% green, `verification.md` complete, `specs/baseline/` synced, change status `DONE`.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T4.1` | `REQ-AZURE-01` .. `REQ-AZURE-06` | Implement unit & integration tests from `test-plan.md` tagged `[Trait("Requirement", "REQ-AZURE-XX")]` and ensure `ProfiticsWebFactory` preserves isolated tests (`DataProtection:Storage=FileSystem`) while testing `Database` mode explicitly. | `tests/Profitics.UnitTests/**`, `tests/Profitics.IntegrationTests/**` |
| `T4.2` | `ALL` | Run `dotnet build Profitics.sln -c Release`, `$env:DOTNET_ROLL_FORWARD="Major"; dotnet test Profitics.sln -c Release --no-build`, and filtered `Requirement~REQ-AZURE-` tests; write `verification.md`. | `specs/changes/003-azure-free-tier-readiness/verification.md` |
| `T4.3` | `ALL` | Sync `specs/baseline/01-auth-and-security.md`, `specs/baseline/02-ksef-and-ingestion.md`, and `specs/baseline/05-storage-seeding-and-desktop.md`; mark `003/spec.md` as `DONE`. | `specs/baseline/*.md`, `specs/changes/003-azure-free-tier-readiness/spec.md` |
