# Wave-Based Task Breakdown — `001-ksef-backfill-and-polling`

| Metadata | Value |
| :--- | :--- |
| **Change ID** | `001-ksef-backfill-and-polling` |
| **Spec / Plan** | [`spec.md`](spec.md), [`plan.md`](plan.md) |
| **Approval Gate** | **HARD STOP** — Do not start Wave 1 until explicit user approval (`"Zatwierdzam, ruszaj z Fazą 3"`). |

---

## Wave 1 — Domain & Persistence (`Domain & Persistence Agent`)
**Owned Paths (Write Access):**
- `src/Profitics.Domain/**`
- `src/Profitics.Application/Common/**`
- `src/Profitics.Infrastructure/Persistence/**`
- `src/Profitics.Infrastructure/Ksef/KsefSyncLogRepository.cs`

| Task ID | Requirements | Description | Done Criteria |
| :--- | :--- | :--- | :--- |
| `T1.1` | `REQ-KSEF-SYNC-03`, `REQ-KSEF-SYNC-10` | Add `KsefSyncMode` enum (`Incremental=1`, `Backfill=2`) and extend `SyncStatus` (`Queued=4`, `Running=5`, `Cancelled=6`). | Compiles cleanly with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` |
| `T1.2` | `REQ-KSEF-SYNC-04` | Add `LastSyncedKsefTimestampUtc` and monotonic `AdvanceSyncCursor(...)` to `KsefConfiguration`. | Monotonic invariant enforced in Domain |
| `T1.3` | `REQ-KSEF-SYNC-03`, `REQ-KSEF-SYNC-09`, `REQ-KSEF-SYNC-10` | Extend `KsefSyncLog` with `Mode`, requested/current chunk dates, `LastCompletedChunkEndUtc`, `TotalChunks`, `CompletedChunks`, `FailedCount`, `UpdatedAtUtc`, and checkpoint lifecycle methods (keeping `Start`/`Complete` backwards compatible). | Existing tests compile; checkpoint methods update counters cleanly |
| `T1.4` | `REQ-KSEF-SYNC-01`..`10` | Update Application `Common/Errors/DomainErrors.cs` (`SyncAlreadyRunning`, `InvalidDateRange`), `Common/Interfaces/` (`IKsefClient` split, `IInvoiceRepository.GetExistingKsefNumbersAsync`, `IKsefSyncLogRepository`, `IKsefSyncCoordinator`, `IKsefScheduleUpdater`), `Common/Models/`, and `Common/Requests/`. | All shared contracts compile in `Profitics.Application` |
| `T1.5` | `REQ-KSEF-SYNC-05` | Implement `InvoiceRepository.GetExistingKsefNumbersAsync` using chunked (`<= 500`) SQL `IN` lookups on normalized `KsefNumber`. | Batch lookup returns `HashSet<string>` in minimal SQL roundtrips |
| `T1.6` | `REQ-KSEF-SYNC-03`, `REQ-KSEF-SYNC-04`, `REQ-KSEF-SYNC-10` | Update `KsefConfigurationConfiguration`, `KsefSyncLogConfiguration`, `KsefSyncLogRepository` (`GetByIdAsync`, `GetActiveAsync`, `GetUnfinishedRunsAsync`, extended `KsefSyncLogDto` projection), and generate EF Core migration `AddKsefBackfillAndPolling`. | `dotnet ef migrations add AddKsefBackfillAndPolling` succeeds cleanly |

**Wave 1 Exit Gate:** `dotnet build Profitics.sln -c Release` succeeds with 0 errors.

---

## Wave 2 — KSeF Engine & Worker (`KSeF Engine & Worker Agent`)
**Owned Paths (Write Access):**
- `src/Profitics.Infrastructure/Ksef/**` *(except `KsefSyncLogRepository.cs` owned in Wave 1)*
- `src/Profitics.Infrastructure/BackgroundJobs/KsefSyncJob.cs`
- `src/Profitics.Infrastructure/KsefStorageModuleExtensions.cs`
- `src/Profitics.Application/Invoices/Import/SyncKsefInvoicesCommandHandler.cs`
- `src/Profitics.Application/Invoices/Import/StartKsefBackfillCommandHandler.cs`
- `src/Profitics.Application/Invoices/Import/StartKsefIncrementalSyncCommandHandler.cs`
- `src/Profitics.Application/Invoices/Import/GetKsefSyncStatusQueryHandler.cs`
- `src/Profitics.Application/KsefSettings/SaveKsefConfigurationCommandHandler.cs`

| Task ID | Requirements | Description | Done Criteria |
| :--- | :--- | :--- | :--- |
| `T2.1` | `REQ-KSEF-SYNC-02`, `REQ-KSEF-SYNC-04`, `REQ-KSEF-SYNC-05`, `REQ-KSEF-SYNC-08` | Refactor `KsefHttpClient` to implement `QueryInvoiceMetadataAsync` (explicit `Subject2`, `Invoicing`, pagination `hasMore` up to 500 pages, timestamp parsing incl. `permanentStorageDate`/`invoicingDate`), `DownloadInvoiceXmlAsync`, and keep `FetchIncomingInvoicesAsync` delegating cleanly; update `LocalKsefClient` & `DynamicKsefClient` (fix Token routing). | Metadata & XML download separated cleanly |
| `T2.2` | `REQ-KSEF-SYNC-08` | Configure `Microsoft.Extensions.Http.Resilience` on KSeF HTTP clients to honor `HTTP 429 Retry-After` (`Delta` & `Date`) + exponential backoff with jitter on `5xx`/`408`. | `429` retry honors `Retry-After` |
| `T2.3` | `REQ-KSEF-SYNC-02`, `REQ-KSEF-SYNC-04`, `REQ-KSEF-SYNC-05`, `REQ-KSEF-SYNC-08`, `REQ-KSEF-SYNC-09` | Implement `KsefDateWindowChunker` (`<= 30`-day chronological windows) and `KsefSyncEngine` (chunk checkpoints, metadata-first batch dedup, max-2 concurrent XML downloads, sequential `UploadInvoiceXmlCommandHandler`, per-invoice error isolation, monotonic cursor updates). | Chunking, dedup, concurrency limit, cursor, and isolation verified |
| `T2.4` | `REQ-KSEF-SYNC-03`, `REQ-KSEF-SYNC-07`, `REQ-KSEF-SYNC-10` | Implement `KsefSyncCoordinator` (singleton `Channel<KsefSyncWorkItem>`, `SemaphoreSlim(1,1)` single-flight lock, `409` duplicate rejection, live `KsefSyncStatusDto`) and `KsefSyncBackgroundWorker : BackgroundService` (startup recovery + channel execution). | Non-blocking queueing, recovery, and single-flight lock work |
| `T2.5` | `REQ-KSEF-SYNC-01`, `REQ-KSEF-SYNC-06`, `REQ-KSEF-SYNC-10` | Implement `StartKsefBackfillCommandHandler`, `StartKsefIncrementalSyncCommandHandler`, `GetKsefSyncStatusQueryHandler`, `HangfireKsefScheduleUpdater`, update `KsefSyncJob` (`AutoSyncEnabled` guard + skip-if-running), update `SaveKsefConfigurationCommandHandler` to sync Hangfire cron, and wire DI in `KsefStorageModuleExtensions.cs`. | Full backend sync pipeline wired cleanly |

**Wave 2 Exit Gate:** `dotnet build Profitics.sln -c Release` succeeds with 0 errors.

---

## Wave 3 — Web UI & API (`Web UI & API Agent`)
**Owned Paths (Write Access):**
- `src/Profitics.Web/Api/KsefSyncApiController.cs`
- `src/Profitics.Web/Api/KsefApiController.cs`
- `src/Profitics.Web/Controllers/SettingsController.cs`
- `src/Profitics.Web/Controllers/UploadsController.cs`
- `src/Profitics.Web/Models/KsefSettingsViewModel.cs`
- `src/Profitics.Web/Models/UploadsViewModel.cs`
- `src/Profitics.Web/Models/PolishUiFormatter.cs`
- `src/Profitics.Web/Views/Shared/_KsefSyncPanel.cshtml`
- `src/Profitics.Web/Views/Settings/Ksef.cshtml`
- `src/Profitics.Web/Views/Uploads/Index.cshtml`

| Task ID | Requirements | Description | Done Criteria |
| :--- | :--- | :--- | :--- |
| `T3.1` | `REQ-KSEF-SYNC-01`, `REQ-KSEF-SYNC-06`, `REQ-KSEF-SYNC-07`, `REQ-KSEF-SYNC-10` | Create `KsefSyncApiController` (`/api/ksef/sync`: `GET status`, `POST backfill`, `POST incremental`, `GET logs`) returning `202 Accepted` / `409 Conflict` / `400 Bad Request`; keep `KsefApiController` (`/api/v1/ksef/*`) compatible. | Swagger & endpoints respond cleanly |
| `T3.2` | `REQ-KSEF-SYNC-01`, `REQ-KSEF-SYNC-06`, `REQ-KSEF-SYNC-10` | Extend `PolishUiFormatter` (`KsefSyncMode` & `Queued`/`Running`/`Cancelled` badges), ViewModels, `SettingsController`, and `UploadsController` (including `[ValidateAntiForgeryToken]` MVC fallback POST actions for backfill & incremental). | ViewModels and controllers pass live sync status & logs |
| `T3.3` | `REQ-KSEF-SYNC-01`, `REQ-KSEF-SYNC-06`, `REQ-KSEF-SYNC-07`, `REQ-KSEF-SYNC-10` | Create Polish Razor partial `_KsefSyncPanel.cshtml` (presets `1m`/`3m`/`6m`/`12m` + custom dates, „Pobierz historię z KSeF”, „Sprawdź nowe teraz”, live progress bar & counters with conditional 2s polling JS when `isRunning == true`, updated logs table) and integrate on `/Settings/Ksef` & `/Uploads`. | Polish UI functional on both routes |

**Wave 3 Exit Gate:** `dotnet build Profitics.sln -c Release` succeeds with 0 errors.

---

## Wave 4 — QA & SDD Compliance (`QA & SDD Compliance Agent`)
**Owned Paths (Write Access):**
- `tests/Profitics.UnitTests/**`
- `tests/Profitics.IntegrationTests/**`
- `specs/changes/001-ksef-backfill-and-polling/verification.md`
- `specs/changes/001-ksef-backfill-and-polling/spec.md` *(status -> `DONE`)*
- `specs/baseline/02-ksef-and-ingestion.md`
- `specs/adr/0005-ksef-async-channel-and-incremental-cursor.md` *(status -> `Accepted`)*

| Task ID | Requirements | Description | Done Criteria |
| :--- | :--- | :--- | :--- |
| `T4.1` | `REQ-KSEF-SYNC-01`..`10` | Implement all unit & integration tests from `test-plan.md` tagged with `[Trait("Requirement", "REQ-KSEF-SYNC-XX")]`. | All new & existing tests compile and pass |
| `T4.2` | All | Run `dotnet build Profitics.sln -c Release` & `DOTNET_ROLL_FORWARD=Major dotnet test Profitics.sln -c Release --no-build`. | 100% green build & test run |
| `T4.3` | All | Complete `verification.md` with exact outputs & `REQ -> Code -> Test` matrix, update `specs/baseline/02-ksef-and-ingestion.md`, mark ADR `Accepted` and `spec.md` `DONE`. | Zero drift, full traceability |
