# Test Plan: `002-fix-ksef-sync-stall-and-empty-query`

- **Change ID:** `002-fix-ksef-sync-stall-and-empty-query`
- **Workflow:** `sdd-bugfix`
- **Specification:** [`specs/changes/002-fix-ksef-sync-stall-and-empty-query/spec.md`](spec.md)
- **Traceability Standard:** Every test carries `[Trait("Requirement", "REQ-KSEF-SYNC-FIX-XX")]` and is executed under `dotnet test Profitics.sln -c Release --no-build`.

---

## 1. Requirement Coverage Matrix (`REQ-* -> Test`)

| Requirement ID | Test ID | Layer / Suite | Scenario & Assertion | Target Test File |
| :--- | :--- | :--- | :--- | :--- |
| `REQ-KSEF-SYNC-FIX-01` | `IT-KSEF-FIX-01` | Integration (SQL Server Testcontainers + real scoped `AppDbContext`) | Parallel `DownloadMissingXmlsBoundedAsync` (`MaxConcurrentXmlDownloads = 2`, 4 missing invoices) via `DynamicKsefClient` sharing one scoped `AppDbContext` completes without `InvalidOperationException` and imports all 4 invoices. | `tests/Profitics.IntegrationTests/Ksef/KsefBackfillAndPollingIntegrationTests.cs` |
| `REQ-KSEF-SYNC-FIX-01` | `UT-KSEF-FIX-01` | Unit | Concurrent calls to `DynamicKsefClient.DownloadInvoiceXmlAsync` invoke `IKsefConfigurationRepository.GetAsync` at most once (serialized) within the scope without overlapping repository awaits. | `tests/Profitics.UnitTests/Ksef/KsefSyncCoordinatorAndWorkerTests.cs` |
| `REQ-KSEF-SYNC-FIX-02` | `UT-KSEF-FIX-02` | Unit | Throwing an unhandled exception inside `TryRunScheduledIncrementalAsync` (`KsefSyncCoordinator`) marks the active `KsefSyncLog` as `SyncStatus.Failed` in DB, clears `_liveStatus`, and releases `_singleFlightLock`. | `tests/Profitics.UnitTests/Ksef/KsefSyncCoordinatorAndWorkerTests.cs` |
| `REQ-KSEF-SYNC-FIX-02` | `UT-KSEF-FIX-03` | Unit | `KsefSyncBackgroundWorker.ExecuteAsync` survives an unhandled exception on queued item #1, marks item #1 as `Failed`, and continues processing queued item #2. | `tests/Profitics.UnitTests/Ksef/KsefSyncCoordinatorAndWorkerTests.cs` |
| `REQ-KSEF-SYNC-FIX-02` | `UT-KSEF-FIX-04` | Unit | Startup recovery marks BOTH orphaned `Queued` and orphaned `Running` `Incremental` logs as `Failed` with restart error message (while preserving `Backfill` up to `MaxAutoResumeAttempts`). | `tests/Profitics.UnitTests/Ksef/KsefSyncCoordinatorAndWorkerTests.cs` |
| `REQ-KSEF-SYNC-FIX-03` | `UT-KSEF-FIX-05` | Unit | Pre-seeded `Running` or `Queued` log with `UpdatedAtUtc` older than `StaleRunTimeoutMinutes` (10 min) and no live in-memory token is automatically transitioned to `Failed` during `GetStatusAsync` / `EnqueueIncrementalAsync`, returning `IsRunning = false` and allowing new runs. | `tests/Profitics.UnitTests/Ksef/KsefSyncCoordinatorAndWorkerTests.cs` |
| `REQ-KSEF-SYNC-FIX-04` | `UT-KSEF-FIX-06` | Unit | `CancelActiveRunAsync` cancels active in-memory token, marks `Queued`/`Running` DB log as `SyncStatus.Cancelled`, clears snapshot, and returns `IsRunning = false`. | `tests/Profitics.UnitTests/Ksef/KsefSyncCoordinatorAndWorkerTests.cs` |
| `REQ-KSEF-SYNC-FIX-04` | `IT-KSEF-FIX-02` | Integration (WebApplicationFactory + SQL Server) | `POST /api/ksef/sync/cancel` cancels an active/stuck DB run (`Status == Cancelled`) and returns `200 OK` with `IsRunning == false`, unblocking subsequent `POST /api/ksef/sync/incremental` (`202 Accepted`). | `tests/Profitics.IntegrationTests/Ksef/KsefBackfillAndPollingIntegrationTests.cs` |
| `REQ-KSEF-SYNC-FIX-05` | `IT-KSEF-FIX-03` | Integration (WebApplicationFactory + SQL Server) | `GET /Uploads` does not expose a coordinator-bypassing sync form, and `POST /Uploads/SyncKsef` routes through `KsefSyncCoordinator` (creates queued/running `KsefSyncLog` with populated `RequestedFromUtc` and `RequestedToUtc`). | `tests/Profitics.IntegrationTests/Ksef/KsefBackfillAndPollingIntegrationTests.cs` |
| `REQ-KSEF-SYNC-FIX-06` | `UT-KSEF-FIX-07` | Unit | Real KSeF 2.0 metadata JSON payload (both `PermanentStorage` with `permanentStorageDate` and `Invoicing` with `invoicingDate` / `invoiceMetadataList` / `invoices`, plus `hasMore` pagination) parses exact UTC timestamps via `EnsureUtc` and sends configured `dateRange.dateType`. | `tests/Profitics.UnitTests/Ksef/KsefHttpClientTests.cs` |
| `REQ-KSEF-SYNC-FIX-06` | `UT-KSEF-FIX-08` | Unit | When KSeF 2.0 metadata returns `isTruncated: true` and `hasMore: false`, `KsefHttpClient` surfaces an explicit failure/warning instead of silently returning partial results as complete. | `tests/Profitics.UnitTests/Ksef/KsefHttpClientTests.cs` |

---

## 2. Verification Commands

```powershell
# 1. Clean Release build
dotnet build Profitics.sln -c Release

# 2. Full unit + integration test suite
$env:DOTNET_ROLL_FORWARD = "Major"
dotnet test Profitics.sln -c Release --no-build

# 3. Requirement-filtered bugfix regression verification
dotnet test Profitics.sln -c Release --no-build --filter "Requirement~REQ-KSEF-SYNC-FIX-"
```
