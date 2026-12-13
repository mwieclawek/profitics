# Task Breakdown: `002-fix-ksef-sync-stall-and-empty-query`

- **Change ID:** `002-fix-ksef-sync-stall-and-empty-query`
- **Workflow:** `sdd-bugfix`
- **Specification:** [`specs/changes/002-fix-ksef-sync-stall-and-empty-query/spec.md`](spec.md)
- **Plan:** [`specs/changes/002-fix-ksef-sync-stall-and-empty-query/plan.md`](plan.md)

---

## Wave Execution Rules
1. **HARD STOP GATE:** Do NOT begin Wave 1 until the user explicitly approves `spec.md`, `plan.md`, `tasks.md`, and `test-plan.md`.
2. Execute waves strictly in order (`Wave 1 -> Wave 2 -> Wave 3 -> Wave 4`).
3. Within a wave, each agent MUST modify **only** its assigned `Owned Paths`.
4. Never run `dotnet build` or `dotnet test` concurrently across agents; run builds sequentially at wave exit gates.

---

## Wave 1 — Domain, Ports & Persistence (`Domain & Application Agent`)
- **Owned Paths:** `src/Profitics.Domain/Entities/KsefSyncLog.cs`, `src/Profitics.Application/**`, `src/Profitics.Infrastructure/Persistence/Repositories/KsefSyncLogRepository.cs`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T1.1` | `REQ-KSEF-SYNC-FIX-03`, `REQ-KSEF-SYNC-FIX-04` | Add `TouchProgress(DateTime)` and `MarkCancelled(DateTime, string)` on `KsefSyncLog` and normalize timestamp setters with `PolishTimeHelper.EnsureUtc`. | `src/Profitics.Domain/Entities/KsefSyncLog.cs` |
| `T1.2` | `REQ-KSEF-SYNC-FIX-04` | Add `CancelActiveRunAsync` to `IKsefSyncCoordinator`, `CancelKsefSyncCommand`, and `CancelKsefSyncCommandHandler` (+ `GetActiveRunsAsync` on `IKsefSyncLogRepository` & `KsefSyncLogRepository`). | `src/Profitics.Application/Common/Interfaces/IKsefAndStoragePorts.cs`, `src/Profitics.Application/Common/Interfaces/IPersistencePorts.cs`, `src/Profitics.Application/Common/Requests/InvoiceImportRequests.cs`, `src/Profitics.Application/Invoices/Import/CancelKsefSyncCommandHandler.cs`, `src/Profitics.Infrastructure/Persistence/Repositories/KsefSyncLogRepository.cs` |

---

## Wave 2 — KSeF Engine, Coordinator, Worker & HttpClient (`KSeF Reliability Agent`)
- **Owned Paths:** `src/Profitics.Infrastructure/Ksef/**`, `src/Profitics.Infrastructure/KsefStorageModuleExtensions.cs`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T2.1` | `REQ-KSEF-SYNC-FIX-01` | Serialize & cache scoped client resolution in `DynamicKsefClient` (`SemaphoreSlim(1, 1)`) so parallel XML downloads never access scoped `AppDbContext` concurrently; log resolved client at `Information`. | `src/Profitics.Infrastructure/Ksef/DynamicKsefClient.cs` |
| `T2.2` | `REQ-KSEF-SYNC-FIX-02`, `REQ-KSEF-SYNC-FIX-03`, `REQ-KSEF-SYNC-FIX-04` | Add `catch` + `MarkRunFailedSafelyAsync` in `TryRunScheduledIncrementalAsync`, explicit `Cancelled`/`Failed` handling on `OperationCanceledException` in `ExecuteQueuedItemAsync`, 10-min stale-run watchdog in `KsefSyncCoordinator`, `CancelActiveRunAsync` with linked CTS, periodic `TouchProgress` in `KsefSyncEngine`, and per-item `try/catch` safety net in `KsefSyncBackgroundWorker`. | `src/Profitics.Infrastructure/Ksef/KsefOptions.cs`, `src/Profitics.Infrastructure/Ksef/KsefSyncEngine.cs`, `src/Profitics.Infrastructure/Ksef/KsefSyncCoordinator.cs`, `src/Profitics.Infrastructure/Ksef/KsefSyncBackgroundWorker.cs` |
| `T2.3` | `REQ-KSEF-SYNC-FIX-06` | Add configurable `QueryDateType` (`PermanentStorage` default, `Invoicing` supported), `isTruncated` handling, `PolishTimeHelper.EnsureUtc` timestamp normalization, and safe `Information` request/response diagnostics in `KsefHttpClient`. | `src/Profitics.Infrastructure/Ksef/KsefHttpClient.cs`, `src/Profitics.Infrastructure/KsefStorageModuleExtensions.cs` |

---

## Wave 3 — Web API & MVC UI (`Web UI & API Agent`)
- **Owned Paths:** `src/Profitics.Web/**`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T3.1` | `REQ-KSEF-SYNC-FIX-04` | Expose `POST /api/ksef/sync/cancel` in `KsefSyncApiController`, add `[ValidateAntiForgeryToken]` `CancelSync` fallback actions in `UploadsController` & `SettingsController`, and render **„Anuluj / Resetuj”** button + JS handler in `_KsefSyncPanel.cshtml`. | `src/Profitics.Web/Api/KsefSyncApiController.cs`, `src/Profitics.Web/Controllers/UploadsController.cs`, `src/Profitics.Web/Controllers/SettingsController.cs`, `src/Profitics.Web/Views/Shared/_KsefSyncPanel.cshtml` |
| `T3.2` | `REQ-KSEF-SYNC-FIX-05` | Remove redundant top-right `Synchronizuj z KSeF` form from `Uploads/Index.cshtml` and route `UploadsController.SyncKsef` through `StartKsefIncrementalSyncCommand` so no trigger bypasses `KsefSyncCoordinator`. | `src/Profitics.Web/Views/Uploads/Index.cshtml`, `src/Profitics.Web/Controllers/UploadsController.cs` |

---

## Wave 4 — Regression Tests, Verification & Baseline Sync (`QA & SDD Compliance Agent`)
- **Owned Paths:** `tests/**`, `specs/**`
- **Exit Gate:** `dotnet build` + `dotnet test` 100% green, `verification.md` complete, `specs/baseline/` synced, change status `DONE`.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T4.1` | `REQ-KSEF-SYNC-FIX-01` .. `REQ-KSEF-SYNC-FIX-06` | Implement all unit and Testcontainers integration regression tests defined in `test-plan.md` with `[Trait("Requirement", "REQ-KSEF-SYNC-FIX-XX")]`. | `tests/Profitics.UnitTests/Ksef/**`, `tests/Profitics.IntegrationTests/Ksef/**` |
| `T4.2` | `ALL` | Run `dotnet build Profitics.sln -c Release` and `$env:DOTNET_ROLL_FORWARD="Major"; dotnet test Profitics.sln -c Release --no-build`; record observed outputs in `verification.md`. | `specs/changes/002-fix-ksef-sync-stall-and-empty-query/verification.md` |
| `T4.3` | `ALL` | Update `specs/baseline/02-ksef-and-ingestion.md` (resolved gaps, `QueryDateType`, cancel endpoint, watchdog) and mark `specs/changes/002-fix-ksef-sync-stall-and-empty-query/spec.md` as `Status: DONE`. | `specs/baseline/02-ksef-and-ingestion.md`, `specs/changes/002-fix-ksef-sync-stall-and-empty-query/spec.md` |
