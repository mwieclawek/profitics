# Verification Report — `001-ksef-backfill-and-polling`

| Metadata | Value |
| :--- | :--- |
| **Change ID** | `001-ksef-backfill-and-polling` |
| **Verification Date** | `2026-12-08` |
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
Czas, który upłynął: 00:00:26.82
```

### Full Test Suite (`$env:DOTNET_ROLL_FORWARD = "Major"; dotnet test Profitics.sln -c Release --no-build`)
```text
Powodzenie! — niepowodzenie: 0, powodzenie: 179, pominięto: 0, łącznie: 179, czas trwania: 1 s - Profitics.UnitTests.dll (net8.0)
Powodzenie! — niepowodzenie: 0, powodzenie: 20, pominięto: 0, łącznie: 20, czas trwania: 29 s - Profitics.IntegrationTests.dll (net8.0)
```

### Requirement Filter Verification (`dotnet test Profitics.sln -c Release --no-build --filter "Requirement=REQ-KSEF-SYNC-01"`)
```text
Powodzenie! — niepowodzenie: 0, powodzenie: 1, pominięto: 0, łącznie: 1, czas trwania: 271 ms - Profitics.UnitTests.dll (net8.0)
Powodzenie! — niepowodzenie: 0, powodzenie: 2, pominięto: 0, łącznie: 2, czas trwania: 7 s - Profitics.IntegrationTests.dll (net8.0)
```

---

## 2. Requirement Traceability Matrix

| Requirement ID | Implementation Files / Symbols | Test Method(s) & `[Trait("Requirement", ...)]` | Status |
| :--- | :--- | :--- | :--- |
| `REQ-KSEF-SYNC-01` | `StartKsefBackfillCommandHandler`, `KsefSyncCoordinator.EnqueueBackfillAsync` (730d limit), `KsefSyncApiController.StartBackfill` (`202 Accepted`), `SettingsController.StartBackfill`, `UploadsController.StartBackfill`, `_KsefSyncPanel.cshtml` | `StartKsefBackfillCommandHandler_AndCoordinator_ValidatesDateRange730DaysAndNotConfigured`, `IT_SYNC_01_BackfillApi_EnqueuesChunksCheckpointsAndUpdatesStatusAndLogs`, `IT_SYNC_05_SettingsAndUploadsViews_RenderBackfillPresetsCheckNowAndStatusHook` | `PASS` |
| `REQ-KSEF-SYNC-02` | `KsefDateWindowChunker.Split`, `KsefHttpClient.QueryInvoiceMetadataAsync` (`Subject2`, `Invoicing`, `pageOffset`/`pageSize=100`, `hasMore` loop up to 500 pages) | `Split_MultiMonthRange_ProducesChronological30DayChunks`, `Split_InvalidOrEmptyRange_ReturnsEmpty`, `QueryInvoiceMetadataAsync_PaginatesAllPagesAndUsesInvoicingSubject2WithoutDownloadingXml`, `IT_SYNC_01_BackfillApi_EnqueuesChunksCheckpointsAndUpdatesStatusAndLogs` | `PASS` |
| `REQ-KSEF-SYNC-03` | `KsefSyncLog` (`Mode`, checkpoints, `ResumeAttemptCount`, `MaxAutoResumeAttempts = 3`), `AddKsefBackfillAndPolling` migration, `KsefSyncCoordinator` (`Channel<KsefSyncWorkItem>`), `KsefSyncBackgroundWorker` (startup recovery), `DynamicKsefClient` | `ExecuteRunAsync_BackfillResumesFromLastCompletedChunkEndUtc`, `KsefSyncBackgroundWorker_StartupRecovery_ResumesBackfillUpTo3TimesAndFailsInterruptedIncremental`, `DynamicKsefClient_WithStoredTokenOrCertInErrorStatus_NeverFallsBackToLocalClient`, `IT_SYNC_01_BackfillApi_EnqueuesChunksCheckpointsAndUpdatesStatusAndLogs` | `PASS` |
| `REQ-KSEF-SYNC-04` | `KsefConfiguration.LastSyncedKsefTimestampUtc`, `AdvanceSyncCursor`, `PolishTimeHelper.EnsureUtc`, `KsefSyncCoordinator.ResolveIncrementalWindow` (`-15 min` overlap), `KsefSyncEngine.UpdateCursorAfterChunk` | `ExecuteRunAsync_IncrementalAdvancesCursorMonotonicallyAndBackfillNeverRegressesIt`, `IT_SYNC_02_IncrementalPolling_UsesBatchDedupAndAdvancesKsefCursor` | `PASS` |
| `REQ-KSEF-SYNC-05` | `InvoiceRepository.GetExistingKsefNumbersAsync` (chunked `<= 500` SQL lookup), `KsefSyncEngine` metadata-first filtering prior to `DownloadInvoiceXmlAsync` | `QueryInvoiceMetadataAsync_PaginatesAllPagesAndUsesInvoicingSubject2WithoutDownloadingXml`, `ExecuteRunAsync_MetadataFirst_SkipsExistingWithoutDownloadingXml`, `IT_SYNC_02_IncrementalPolling_UsesBatchDedupAndAdvancesKsefCursor`, `IT_SYNC_04_GetExistingKsefNumbersAsync_BatchLookupOver500Items_WorksAgainstSqlServer` | `PASS` |
| `REQ-KSEF-SYNC-06` | `KsefSyncJob`, `KsefSyncCoordinator.TryRunScheduledIncrementalAsync`, `HangfireKsefScheduleUpdater`, `SaveKsefConfigurationCommandHandler` schedule sync, `StartKsefIncrementalSyncCommandHandler`, `POST /api/ksef/sync/incremental`, `_KsefSyncPanel.cshtml` („Sprawdź nowe teraz”) | `KsefSyncJob_AndCoordinator_WhenAutoSyncDisabled_SkipsWithoutQueryingKsef`, `HangfireKsefScheduleUpdater_ConvertsIntervalsToValidCronExpressions`, `IT_SYNC_05_SettingsAndUploadsViews_RenderBackfillPresetsCheckNowAndStatusHook` | `PASS` |
| `REQ-KSEF-SYNC-07` | `KsefSyncCoordinator` (`SemaphoreSlim(1,1)` + `IKsefSyncLogRepository.GetActiveAsync`), `DomainErrors.KsefApi.SyncAlreadyRunning` (`409 Conflict`) | `Coordinator_WhenRunAlreadyActive_ReturnsConflictError`, `IT_SYNC_03_ConcurrentSyncTrigger_Returns409Conflict` | `PASS` |
| `REQ-KSEF-SYNC-08` | `KsefStorageModuleExtensions.ConfigureKsefResilience` (`429 Retry-After` + exponential backoff), `KsefOptions.MaxConcurrentXmlDownloads` (default `2`), `KsefSyncEngine.DownloadMissingXmlsBoundedAsync` | `QueryAndDownload_OnHttp429WithRetryAfter_HonorsDelayAndRetries`, `ExecuteRunAsync_BoundsXmlDownloadsToMaxConfiguredConcurrency` | `PASS` |
| `REQ-KSEF-SYNC-09` | `KsefSyncEngine` sequential ingestion error isolation & cursor failure guard, `KsefAuthProtocolHelper.CreateHttpFailure` (`401`/`403` `AuthenticationFailed`), `DynamicKsefClient` | `ExecuteRunAsync_SingleInvoiceFailure_IsolatesErrorContinuesAndGuardsIncrementalCursor`, `DynamicKsefClient_WithStoredTokenOrCertInErrorStatus_NeverFallsBackToLocalClient` | `PASS` |
| `REQ-KSEF-SYNC-10` | `KsefSyncStatusDto`, `KsefSyncLogDto`, `KsefSyncApiController` (`/api/ksef/sync/status`, `/logs`), `PolishUiFormatter` (`GetSyncModeBadge`, `GetSyncStatusBadge`), `_KsefSyncPanel.cshtml` (2s conditional polling JS + progress bar + table) | `IT_SYNC_01_BackfillApi_EnqueuesChunksCheckpointsAndUpdatesStatusAndLogs`, `IT_SYNC_05_SettingsAndUploadsViews_RenderBackfillPresetsCheckNowAndStatusHook` | `PASS` |

---

## 3. Constitutional Compliance Checklist

- [x] Clean Architecture boundaries preserved (`Profitics.Domain` & `Profitics.Application` compiled with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, 0 warnings)
- [x] No plaintext secrets in code, logs, or API responses
- [x] `[ValidateAntiForgeryToken]` on all new MVC POST actions (`SettingsController.StartBackfill`/`CheckNow`, `UploadsController.StartBackfill`/`CheckNow`)
- [x] Time logic decoupled via `TimeProvider` and normalized safely via `PolishTimeHelper.EnsureUtc`
- [x] All new tests annotated with `[Trait("Requirement", "REQ-KSEF-SYNC-XX")]`
- [x] Language policy respected (English C#/SQL/comments, Polish Razor UI & user messages)

---

## 4. Baseline Synchronization

- [x] [`specs/baseline/02-ksef-and-ingestion.md`](../../baseline/02-ksef-and-ingestion.md) updated to synchronized post-001 state
- [x] [`specs/adr/0005-ksef-async-channel-and-incremental-cursor.md`](../../adr/0005-ksef-async-channel-and-incremental-cursor.md) marked `Accepted`
- [x] [`specs/changes/001-ksef-backfill-and-polling/spec.md`](spec.md) and [`plan.md`](plan.md) marked `DONE`
