# Test Plan & Requirement Traceability Matrix — `001-ksef-backfill-and-polling`

| Metadata | Value |
| :--- | :--- |
| **Change ID** | `001-ksef-backfill-and-polling` |
| **Frameworks** | `xUnit 2.9.2`, `FluentAssertions 6.12.2`, `NSubstitute 5.3.0`, `FakeTimeProvider`, `Testcontainers.MsSql`, `WebApplicationFactory<Program>` |
| **Mandatory Trait** | Every test MUST carry `[Trait("Requirement", "REQ-KSEF-SYNC-XX")]` |

---

## 1. Unit Tests (`tests/Profitics.UnitTests/Ksef/`)

| Test ID | `[Trait("Requirement", ...)]` | Test Class & Method | Scenario & Expected Assertions |
| :--- | :--- | :--- | :--- |
| `UT-SYNC-01` | `REQ-KSEF-SYNC-02` | `KsefDateWindowChunkerTests.Split_MultiMonthRange_ProducesChronological30DayChunks` | Splits 105-day range into chronological `<= 30`-day contiguous windows covering exact `[from, to]`. |
| `UT-SYNC-02` | `REQ-KSEF-SYNC-02`, `REQ-KSEF-SYNC-05` | `KsefHttpClientTests.QueryInvoiceMetadataAsync_PaginatesAllPagesAndUsesInvoicingSubject2` | Stubs `hasMore=true` across 3 pages; asserts `Subject2`, `dateType="Invoicing"`, `pageOffset` increments, and 0 XML downloads inside metadata method. |
| `UT-SYNC-03` | `REQ-KSEF-SYNC-08` | `KsefHttpClientTests.QueryAndDownload_OnHttp429WithRetryAfter_WaitsAndRetries` | Returns `HTTP 429` with `Retry-After: 1` then `200 OK`; asserts retry succeeds and elapsed delay honors `Retry-After`. |
| `UT-SYNC-04` | `REQ-KSEF-SYNC-04` | `KsefSyncEngineTests.ExecuteIncremental_UsesCursorMinus15MinAndAdvancesMonotonically` | Cursor `10:00Z`, `FakeTimeProvider` `10:15Z`, invoice with `IssueDate = 20 days ago` and `invoicingDate = 10:05Z`; queries `09:45Z..10:15Z` and advances cursor monotonically; historical backfill does not regress cursor. |
| `UT-SYNC-05` | `REQ-KSEF-SYNC-05` | `KsefSyncEngineTests.ExecuteRun_MetadataFirst_SkipsExistingWithoutDownloadingXml` | Metadata returns 5 items, 4 already in `GetExistingKsefNumbersAsync`; asserts `DownloadInvoiceXmlAsync` called **1** time (`SkippedDuplicateCount == 4`, `ImportedCount == 1`); when all 5 exist, `DownloadInvoiceXmlAsync` receives **0** calls. |
| `UT-SYNC-06` | `REQ-KSEF-SYNC-08` | `KsefSyncEngineTests.ExecuteRun_BoundsXmlDownloadsToMaxTwoConcurrent` | Tracks active concurrent `DownloadInvoiceXmlAsync` count across 8 missing invoices; asserts `maxObservedConcurrency <= 2`. |
| `UT-SYNC-07` | `REQ-KSEF-SYNC-09` | `KsefSyncEngineTests.ExecuteRun_SingleInvoiceDownloadOrParseError_IsolatesFailureAndContinues` | 3 missing invoices where #2 fails download/parse; asserts #1 and #3 import, `FailedCount == 1`, `Status == PartiallyFailed`, and incremental cursor does not advance past #2. |
| `UT-SYNC-08` | `REQ-KSEF-SYNC-03` | `KsefSyncEngineTests.ExecuteBackfill_PersistsPerChunkCheckpointsAndResumesFromLastCompletedChunk` | Resumes `Backfill` log with `LastCompletedChunkEndUtc` set after chunk 1; asserts chunk 1 is skipped and chunks 2..N execute and update counters. |
| `UT-SYNC-09` | `REQ-KSEF-SYNC-06` | `KsefSyncJobTests.ExecuteAsync_WhenAutoSyncDisabled_SkipsWithoutQueryingKsef` | `AutoSyncEnabled = false` -> returns cleanly with 0 calls to coordinator/KSeF; when enabled, invokes `TryRunScheduledIncrementalAsync`. |
| `UT-SYNC-10` | `REQ-KSEF-SYNC-07` | `KsefSyncCoordinatorTests.Enqueue_WhenRunAlreadyActive_ReturnsConflictError` | While first run holds single-flight lock, second `EnqueueBackfillAsync` / `EnqueueIncrementalAsync` returns `KsefApi.SyncAlreadyRunning` (`ErrorType.Conflict`). |
| `UT-SYNC-11` | `REQ-KSEF-SYNC-01` | `StartKsefBackfillCommandHandlerTests.HandleAsync_ValidatesNotConfiguredAndDateRange` | Rejects `NotConfigured`, `from > to`, and `> 730` days; enqueues valid `1m`/`3m`/`6m`/`12m`/custom request returning `Queued` status. |

---

## 2. Integration Tests (`tests/Profitics.IntegrationTests/Ksef/`)

| Test ID | `[Trait("Requirement", ...)]` | Test Class & Method | Setup & Assertions (Testcontainers MS SQL + `WebApplicationFactory`) |
| :--- | :--- | :--- | :--- |
| `IT-SYNC-01` | `REQ-KSEF-SYNC-01`, `REQ-KSEF-SYNC-02`, `REQ-KSEF-SYNC-03`, `REQ-KSEF-SYNC-10` | `KsefBackfillAndPollingIntegrationTests.BackfillApi_EnqueuesChunksCheckpointsAndUpdatesStatusAndLogs` | Authenticated `POST /api/ksef/sync/backfill` (65-day range -> 3 chunks) returns `202 Accepted`; polls `GET /api/ksef/sync/status` until complete; verifies `KsefSyncLogs` row (`Mode=Backfill`, `CompletedChunks=3`, `TotalChunks=3`), invoices persisted in SQL, and `GET /api/ksef/sync/logs` returns `Backfill` entry. |
| `IT-SYNC-02` | `REQ-KSEF-SYNC-04`, `REQ-KSEF-SYNC-05` | `KsefBackfillAndPollingIntegrationTests.IncrementalPolling_UsesBatchDedupAndAdvancesKsefCursor` | Seeds 1 existing invoice in SQL, triggers `POST /api/ksef/sync/incremental` with stubbed `IKsefClient` returning 2 metadata items (1 existing, 1 new); verifies `DownloadInvoiceXmlAsync` called once, `SkippedDuplicateCount=1`, `ImportedCount=1`, and `dbo.KsefConfigurations.LastSyncedKsefTimestampUtc` updated in SQL. |
| `IT-SYNC-03` | `REQ-KSEF-SYNC-07` | `KsefBackfillAndPollingIntegrationTests.ConcurrentSyncTrigger_Returns409Conflict` | Seeds active `Running` `KsefSyncLog` (or blocks stubbed sync on `TaskCompletionSource`), fires concurrent `POST /api/ksef/sync/incremental` & `POST /api/ksef/sync/backfill`; asserts HTTP `409 Conflict` (`ProblemDetails` with `errorCode = "KsefApi.SyncAlreadyRunning"`). |
| `IT-SYNC-04` | `REQ-KSEF-SYNC-03` | `KsefBackfillAndPollingIntegrationTests.GetExistingKsefNumbersAsync_BatchLookupOver500Items_WorksAgainstSqlServer` | Inserts 600 invoices in SQL Server and queries `GetExistingKsefNumbersAsync` with 1100 candidate numbers; asserts exact 600-item `HashSet` returned without SQL parameter limit errors. |
| `IT-SYNC-05` | `REQ-KSEF-SYNC-01`, `REQ-KSEF-SYNC-06`, `REQ-KSEF-SYNC-10` | `KsefBackfillAndPollingIntegrationTests.SettingsAndUploadsViews_RenderBackfillPresetsCheckNowAndLogs` | Authenticated `GET /Settings/Ksef` and `GET /Uploads` render presets (`1 miesiąc`, `12 miesięcy`), „Pobierz historię z KSeF”, „Sprawdź nowe teraz”, and `/api/ksef/sync/status` endpoint hook. |
