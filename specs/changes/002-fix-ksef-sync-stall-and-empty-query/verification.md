# Verification Report — `002-fix-ksef-sync-stall-and-empty-query`

| Metadata | Value |
| :--- | :--- |
| **Change ID** | `002-fix-ksef-sync-stall-and-empty-query` |
| **Workflow** | `sdd-bugfix` |
| **Verification Date** | `2026-12-09` |
| **Result** | `PASS` |

---

## 1. Build & Test Execution Evidence

### Build (`dotnet build Profitics.sln -c Release`)
```text
  Profitics.Domain -> C:\Users\matte\Desktop\profitics\src\Profitics.Domain\bin\Release\net8.0\Profitics.Domain.dll
  Profitics.Application -> C:\Users\matte\Desktop\profitics\src\Profitics.Application\bin\Release\net8.0\Profitics.Application.dll
  Profitics.Infrastructure -> C:\Users\matte\Desktop\profitics\src\Profitics.Infrastructure\bin\Release\net8.0\Profitics.Infrastructure.dll
  Profitics.Web -> C:\Users\matte\Desktop\profitics\src\Profitics.Web\bin\Release\net8.0\Profitics.Web.dll
  Profitics.Desktop -> C:\Users\matte\Desktop\profitics\src\Profitics.Desktop\bin\Release\net8.0\Profitics.Desktop.dll
  Profitics.IntegrationTests -> C:\Users\matte\Desktop\profitics\tests\Profitics.IntegrationTests\bin\Release\net8.0\Profitics.IntegrationTests.dll
  Profitics.UnitTests -> C:\Users\matte\Desktop\profitics\tests\Profitics.UnitTests\bin\Release\net8.0\Profitics.UnitTests.dll

Kompilacja powiodła się.
    Ostrzeżenia: 0
    Liczba błędów: 0
Czas, który upłynął: 00:00:10.57
```

### Full Test Suite (`$env:DOTNET_ROLL_FORWARD = "Major"; dotnet test Profitics.sln -c Release --no-build`)
```text
Powodzenie!    — niepowodzenie:     0, powodzenie:   187, pominięto:     0, łącznie:   187, czas trwania: 1 s - Profitics.UnitTests.dll (net8.0)
Powodzenie!    — niepowodzenie:     0, powodzenie:    23, pominięto:     0, łącznie:    23, czas trwania: 17 s - Profitics.IntegrationTests.dll (net8.0)
```

### Bugfix Requirement Filter (`$env:DOTNET_ROLL_FORWARD = "Major"; dotnet test Profitics.sln -c Release --no-build --filter "Requirement~REQ-KSEF-SYNC-FIX-"`)
```text
Powodzenie!    — niepowodzenie:     0, powodzenie:     8, pominięto:     0, łącznie:     8, czas trwania: 566 ms - Profitics.UnitTests.dll (net8.0)
Powodzenie!    — niepowodzenie:     0, powodzenie:     3, pominięto:     0, łącznie:     3, czas trwania: 4 s - Profitics.IntegrationTests.dll (net8.0)
```

---

## 2. Requirement Traceability Matrix (`REQ-KSEF-SYNC-FIX-*`)

| Requirement ID | Implementation Files / Symbols | Test Method(s) & `[Trait("Requirement", ...)]` | Status |
| :--- | :--- | :--- | :--- |
| `REQ-KSEF-SYNC-FIX-01` | `DynamicKsefClient` (`SemaphoreSlim(1,1)` + scoped cache + `Information` logging), `KsefSyncEngine.DownloadMissingXmlsBoundedAsync` | `UT_KSEF_FIX_01_DynamicKsefClient_ConcurrentXmlDownloads_SerializesAndCachesConfigResolution`, `IT_KSEF_FIX_01_ParallelXmlDownloadViaDynamicKsefClient_SharingRealScopedDbContext_Succeeds` | `PASS` |
| `REQ-KSEF-SYNC-FIX-02` | `KsefSyncCoordinator.TryRunScheduledIncrementalAsync` (`try/catch/finally`), `ExecuteQueuedItemAsync` (cancellation/error handling), `KsefSyncBackgroundWorker.ExecuteAsync` (per-item `try/catch` + startup recovery of `Queued` & `Running` runs) | `UT_KSEF_FIX_02_TryRunScheduledIncrementalAsync_WhenEngineThrowsUnhandledException_MarksRunFailedAndReleasesLock`, `UT_KSEF_FIX_03_KsefSyncBackgroundWorker_WhenFirstQueuedRunThrows_SurvivesAndProcessesNextRun`, `UT_KSEF_FIX_04_StartupRecovery_MarksBothOrphanedQueuedAndRunningIncrementalRunsAsFailed` | `PASS` |
| `REQ-KSEF-SYNC-FIX-03` | `KsefOptions.StaleRunTimeoutMinutes` (`10`), `KsefSyncLog.TouchProgress`, `KsefSyncHeartbeatContext`, `KsefRetryHeartbeatHandler`, `KsefStorageModuleExtensions.ConfigureKsefResilience` (`OnRetry`), `KsefSyncCoordinator.CleanupStaleRunsAsync` | `UT_KSEF_FIX_05_StaleRunWatchdog_WhenRunExceedsTimeoutWithoutHeartbeat_MarksFailedAndUnblocks`, `UT_KSEF_FIX_07_QueryInvoiceMetadataAsync_SupportsPermanentStorageDefaultAndInvoicingOverrideWithRealJsonAndHeartbeats` | `PASS` |
| `REQ-KSEF-SYNC-FIX-04` | `KsefSyncLog.MarkCancelled`, `IKsefSyncCoordinator.CancelActiveRunAsync`, `CancelKsefSyncCommandHandler`, `KsefSyncApiController.CancelSync` (`POST /api/ksef/sync/cancel`), `UploadsController.CancelSync`, `SettingsController.CancelSync`, `_KsefSyncPanel.cshtml` („Anuluj / Resetuj”) | `UT_KSEF_FIX_06_CancelActiveRunAsync_MarksUnfinishedRunsCancelledAndUnblocksPanel`, `IT_KSEF_FIX_02_CancelEndpoint_MarksStuckDbRunCancelledAndUnblocksSubsequentSync`, `IT_KSEF_FIX_03_UploadsPageHasSingleCoordinatorPathAndSyncKsefFormUsesCoordinator` | `PASS` |
| `REQ-KSEF-SYNC-FIX-05` | `Uploads/Index.cshtml` (removed duplicate `Synchronizuj z KSeF` form), `UploadsController.SyncKsef` (routed to `CheckNow` / `StartKsefIncrementalSyncCommand`) | `IT_KSEF_FIX_03_UploadsPageHasSingleCoordinatorPathAndSyncKsefFormUsesCoordinator` | `PASS` |
| `REQ-KSEF-SYNC-FIX-06` | `KsefOptions.QueryDateType` (`PermanentStorage` default / `Invoicing` override), `KsefHttpClient` (`isTruncated` guard, `PolishTimeHelper.EnsureUtc`, `Information` diagnostics) | `UT_KSEF_FIX_07_QueryInvoiceMetadataAsync_SupportsPermanentStorageDefaultAndInvoicingOverrideWithRealJsonAndHeartbeats`, `UT_KSEF_FIX_08_QueryInvoiceMetadataAsync_WhenIsTruncatedWithHasMoreFalse_ReturnsFailureInsteadOfSilentPartialSuccess` | `PASS` |

---

## 3. Constitutional Compliance Checklist

- [x] Zero external/EF/ASP.NET dependencies added to `Profitics.Domain` or `Profitics.Application`.
- [x] `[ValidateAntiForgeryToken]` preserved on all state-mutating MVC POST actions (`SyncKsef`, `CancelSync`, `CheckNow`, `StartBackfill`).
- [x] No KSeF tokens, JWTs, or certificate secrets logged in `Information`/`Warning`/`Error` diagnostics.
- [x] Zero schema migrations required (reuses `KsefSyncLog.UpdatedAtUtc` and `SyncStatus.Cancelled`).
- [x] English code & comments; 100% Polish UI strings (`Anuluj / Resetuj`, error/status alerts).
