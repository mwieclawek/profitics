# Implementation Plan — `001-ksef-backfill-and-polling`

| Metadata | Value |
| :--- | :--- |
| **Change ID** | `001-ksef-backfill-and-polling` |
| **Spec Reference** | [`specs/changes/001-ksef-backfill-and-polling/spec.md`](spec.md) |
| **ADR Reference** | [`specs/adr/0005-ksef-async-channel-and-incremental-cursor.md`](../../adr/0005-ksef-async-channel-and-incremental-cursor.md) |
| **Status** | `DRAFT` *(Awaiting Human Approval Gate before Phase 3)* |

---

## 1. Architectural Overview

```text
MVC UI (_KsefSyncPanel on /Settings/Ksef & /Uploads)
   ├── POST /api/ksef/sync/backfill     ──► KsefSyncCoordinator.EnqueueBackfillAsync()  ──► 202 Accepted / 409 Conflict
   ├── POST /api/ksef/sync/incremental  ──► KsefSyncCoordinator.EnqueueIncrementalAsync()──► 202 Accepted / 409 Conflict
   ├── GET  /api/ksef/sync/status       ──► KsefSyncCoordinator.GetStatusAsync()         ──► 200 KsefSyncStatusDto
   └── GET  /api/ksef/sync/logs         ──► GetKsefSyncLogsQueryHandler                  ──► 200 IReadOnlyList<KsefSyncLogDto>

Hangfire KsefSyncJob (dynamic cron from SyncIntervalMinutes)
   └──► Checks AutoSyncEnabled == true & configured ──► KsefSyncCoordinator.TryRunScheduledIncrementalAsync()

KsefSyncBackgroundWorker (BackgroundService)
   └──► On start: recover unfinished Backfill / mark stale Incremental as Failed
   └──► Reads Channel<KsefSyncWorkItem>(capacity: 4, SingleReader = true)
           └──► Acquires SemaphoreSlim(1,1) ──► KsefSyncEngine.ExecuteRunAsync(...)
                   ├──► KsefDateWindowChunker (<= 30-day chronological windows)
                   ├──► IKsefClient.QueryInvoiceMetadataAsync (Subject2, Invoicing, pageSize=100)
                   ├──► IInvoiceRepository.GetExistingKsefNumbersAsync (batch dedup)
                   ├──► Bounded SemaphoreSlim(2,2) IKsefClient.DownloadInvoiceXmlAsync (429 Retry-After)
                   ├──► Sequential UploadInvoiceXmlCommandHandler (per-invoice error isolation)
                   └──► Persist chunk checkpoint on KsefSyncLog + monotonic LastSyncedKsefTimestampUtc
```

---

## 2. Layer-by-Layer Design

### 2.1 Domain (`src/Profitics.Domain`)
1. **New Enum `KsefSyncMode` (`Enums/KsefSyncMode.cs`):**
   - `Incremental = 1`
   - `Backfill = 2`
2. **Extend `SyncStatus` (`Enums/SyncStatus.cs`):**
   - Preserve existing values: `Succeeded = 1`, `PartiallyFailed = 2`, `Failed = 3`
   - Add: `Queued = 4`, `Running = 5`, `Cancelled = 6`
3. **Update `KsefConfiguration` (`Entities/KsefConfiguration.cs`):**
   - Add `public DateTime? LastSyncedKsefTimestampUtc { get; private set; }`
   - Add `public void AdvanceSyncCursor(DateTime candidateKsefTimestampUtc, DateTime utcNow)` enforcing monotonic advancement (`DateTime.SpecifyKind(..., Utc)` — updates only when `LastSyncedKsefTimestampUtc is null || candidate > LastSyncedKsefTimestampUtc`).
4. **Update `KsefSyncLog` (`Entities/KsefSyncLog.cs`):**
   - Add properties:
     - `KsefSyncMode Mode { get; private set; }` (default `Incremental`)
     - `DateTime? RequestedFromUtc { get; private set; }`
     - `DateTime? RequestedToUtc { get; private set; }`
     - `DateTime? CurrentChunkFromUtc { get; private set; }`
     - `DateTime? CurrentChunkToUtc { get; private set; }`
     - `DateTime? LastCompletedChunkEndUtc { get; private set; }`
     - `int TotalChunks { get; private set; }`
     - `int CompletedChunks { get; private set; }`
     - `int FailedCount { get; private set; }`
     - `DateTime UpdatedAtUtc { get; private set; }`
   - Add lifecycle methods:
     - `Start(DateTime startedAtUtc)` (preserved for backwards compatibility, sets `Mode = Incremental`, `UpdatedAtUtc = startedAtUtc`)
     - `CreateQueued(KsefSyncMode mode, DateTime requestedFromUtc, DateTime requestedToUtc, int totalChunks, DateTime utcNow)`
     - `MarkRunning(DateTime utcNow)`
     - `BeginChunk(DateTime chunkFromUtc, DateTime chunkToUtc, DateTime utcNow)`
     - `RecordChunkCheckpoint(DateTime chunkEndUtc, int fetchedDelta, int importedDelta, int skippedDelta, int failedDelta, string? chunkErrors, DateTime utcNow)`
     - `CompleteRun(DateTime completedAtUtc, SyncStatus finalStatus, string? errorMessage = null)`
     - `Complete(...)` (existing signature preserved for existing tests; delegates/updates `UpdatedAtUtc`)

### 2.2 Persistence & EF Core Migration (`src/Profitics.Infrastructure/Persistence`)
1. **`KsefConfigurationConfiguration.cs`:**
   - Map `LastSyncedKsefTimestampUtc` (`datetime2(3) NULL`).
2. **`KsefSyncLogConfiguration.cs`:**
   - Map `Mode` (`int NOT NULL`, default `1`), `RequestedFromUtc` (`datetime2(3) NULL`), `RequestedToUtc` (`datetime2(3) NULL`), `CurrentChunkFromUtc` (`datetime2(3) NULL`), `CurrentChunkToUtc` (`datetime2(3) NULL`), `LastCompletedChunkEndUtc` (`datetime2(3) NULL`), `TotalChunks` (`int NOT NULL`, default `0`), `CompletedChunks` (`int NOT NULL`, default `0`), `FailedCount` (`int NOT NULL`, default `0`), `UpdatedAtUtc` (`datetime2(3) NOT NULL`).
   - Add index `IX_KsefSyncLogs_Status_UpdatedAtUtc` on `(Status, UpdatedAtUtc)`.
3. **`IInvoiceRepository` / `InvoiceRepository.cs`:**
   - Add `Task<IReadOnlySet<string>> GetExistingKsefNumbersAsync(IEnumerable<string> ksefNumbers, CancellationToken cancellationToken = default)`:
     - Normalizes via `KsefReferenceNumber.Create(...)`, deduplicates, chunks into batches of `500`, queries `AsNoTracking().Where(x => x.KsefNumber != null && batch.Contains(x.KsefNumber)).Select(x => x.KsefNumber!.Value)`, returns `HashSet<string>(StringComparer.Ordinal)`.
4. **`IKsefSyncLogRepository` / `KsefSyncLogRepository.cs`:**
   - Add:
     - `Task<KsefSyncLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)` (tracked for updates)
     - `Task<KsefSyncLog?> GetActiveAsync(CancellationToken cancellationToken = default)` (latest `Queued` or `Running`)
     - `Task<IReadOnlyList<KsefSyncLog>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default)` (all `Queued` or `Running` ordered by `StartedAtUtc ASC`)
     - Update `GetRecentLogsAsync` projection to populate extended `KsefSyncLogDto` fields.
5. **EF Core Migration:**
   - Generate `AddKsefBackfillAndPolling` via `dotnet ef migrations add AddKsefBackfillAndPolling`.

### 2.3 Application (`src/Profitics.Application`)
1. **Errors (`Common/Errors/DomainErrors.cs`):**
   - `KsefApi.SyncAlreadyRunning` (`ErrorType.Conflict`)
   - `KsefApi.InvalidDateRange(string detail)` (`ErrorType.Validation`)
2. **Interfaces (`Common/Interfaces/IKsefAndStoragePorts.cs` & `IIteration2Ports.cs`):**
   - Add `KsefInvoiceMetadataDto(string KsefNumber, DateTime InvoicingTimestampUtc)` and `KsefMetadataPageResultDto(IReadOnlyList<KsefInvoiceMetadataDto> Items, bool HasMore)`.
   - Extend `IKsefClient`:
     - Keep `FetchIncomingInvoicesAsync(sinceUtc, untilUtc, ct)` for compatibility.
     - Add `QueryInvoiceMetadataAsync(DateTime sinceUtc, DateTime untilUtc, CancellationToken ct = default)` returning `Result<IReadOnlyList<KsefInvoiceMetadataDto>>` (internally paginates all pages for the `<= 30`-day window).
     - Add `DownloadInvoiceXmlAsync(string ksefNumber, CancellationToken ct = default)` returning `Result<byte[]>`.
   - Add `IKsefSyncCoordinator` (`EnqueueBackfillAsync`, `EnqueueIncrementalAsync`, `TryRunScheduledIncrementalAsync`, `GetStatusAsync`).
   - Add `IKsefScheduleUpdater` (`SyncSchedule(bool autoSyncEnabled, int syncIntervalMinutes)`).
3. **Models & Requests (`Common/Models/InvoiceImportModels.cs`, `Common/Requests/InvoiceImportRequests.cs`):**
   - Extend `KsefSyncLogDto` with `Mode`, `RequestedFromUtc`, `RequestedToUtc`, `CurrentChunkFromUtc`, `CurrentChunkToUtc`, `TotalChunks`, `CompletedChunks`, `FailedCount`.
   - Add `KsefSyncStatusDto` (`IsRunning`, `ActiveRunId`, `Mode`, `Status`, `StartedAtUtc`, `RequestedFromUtc`, `RequestedToUtc`, `CurrentChunkFromUtc`, `CurrentChunkToUtc`, `TotalChunks`, `CompletedChunks`, `FetchedCount`, `ImportedCount`, `SkippedDuplicateCount`, `FailedCount`, `LastSyncedKsefTimestampUtc`, `LastCompletedRun`).
   - Add `StartKsefBackfillCommand(DateTime FromUtc, DateTime ToUtc) : ICommand<KsefSyncStatusDto>`, `StartKsefIncrementalSyncCommand : ICommand<KsefSyncStatusDto>`, `GetKsefSyncStatusQuery : IQuery<KsefSyncStatusDto>`.
4. **Handlers:**
   - `SaveKsefConfigurationCommandHandler`: inject optional `IKsefScheduleUpdater?`, invoke `SyncSchedule(configuration.AutoSyncEnabled, configuration.SyncIntervalMinutes)` after commit.
   - `SyncKsefInvoicesCommandHandler`: keep existing command working (can route through `KsefDateWindowChunker` / metadata-first helper or delegate) so all existing unit tests remain valid while also supporting the new engine.
   - `StartKsefBackfillCommandHandler`, `StartKsefIncrementalSyncCommandHandler`, `GetKsefSyncStatusQueryHandler`: validate config/dates and delegate to `IKsefSyncCoordinator`.

### 2.4 Infrastructure & Background Processing (`src/Profitics.Infrastructure`)
1. **`KsefHttpClient.cs`:**
   - Implement `QueryInvoiceMetadataAsync(sinceUtc, untilUtc, ct)`:
     - Queries `POST invoices/query/metadata?pageOffset={pageOffset}&pageSize=100` (with `pageOffset == 0` also passing `?pageOffset=0&pageSize=100` or clean path; keep `pageOffset == 0` path `"invoices/query/metadata"` for existing test compatibility and `pageOffset > 0` `$"invoices/query/metadata?pageOffset={pageOffset}&pageSize={DefaultPageSize}"`).
     - Body: `{ subjectType = "Subject2", dateRange = new { dateType = "Invoicing", from = ..., to = ... } }`.
     - Loop `while (hasMore && pageOffset < MaxPagesPerChunk)` (`MaxPagesPerChunk = 500`).
     - Parse timestamps checking `permanentStorageDate`, `invoicingDate`, `invoicingTimestamp`, `acquisitionDate`, `acquisitionTimestamp`.
   - Implement `DownloadInvoiceXmlAsync(ksefNumber, ct)`: `GET invoices/ksef/{ksefNumber}` with `Accept: application/xml`.
   - `FetchIncomingInvoicesAsync` delegates to `QueryInvoiceMetadataAsync` + `DownloadInvoiceXmlAsync`.
2. **HTTP Resilience (`KsefStorageModuleExtensions.cs`):**
   - Replace plain `.AddStandardResilienceHandler()` on `"KsefAuth"` and `KsefHttpClient` with configured resilience:
     - `AttemptTimeout = 30s`, `TotalRequestTimeout = 180s`
     - `Retry`: `MaxRetryAttempts = 4`, `BackoffType = DelayBackoffType.Exponential`, `UseJitter = true`, `Delay = 1s`, handle `5xx`, `408`, **`429 TooManyRequests`**, and custom `DelayGenerator` parsing `response.Headers.RetryAfter` (`Delta` or `Date`, clamped `1s..60s`).
3. **`DynamicKsefClient.cs` & `LocalKsefClient.cs`:**
   - `LocalKsefClient` implements `QueryInvoiceMetadataAsync` (empty list) and `DownloadInvoiceXmlAsync` (`NotFound` failure).
   - `DynamicKsefClient` implements both new methods and routes to `KsefHttpClient` whenever DB config has valid credentials (`!string.IsNullOrWhiteSpace(EncryptedToken)` for `Token` mode, or `!string.IsNullOrWhiteSpace(CertificateBlobPath)` for `XadesCertificate` mode), or `Ksef:Mode == "Http"` with cert path.
4. **Sync Engine & Worker (`Infrastructure/Ksef/` & `BackgroundJobs/`):**
   - `KsefDateWindowChunker`: splits `[fromUtc, toUtc]` into chronological `(FromUtc, ToUtc)` windows of max `TimeSpan.FromDays(30)`.
   - `KsefSyncEngine` (scoped):
     - Executes a `KsefSyncLog` run chunk-by-chunk (resuming from `LastCompletedChunkEndUtc` when present).
     - Per chunk:
       1. `BeginChunk(...)` + `SaveChangesAsync()`
       2. `QueryInvoiceMetadataAsync`
       3. `GetExistingKsefNumbersAsync` -> filter missing items; count duplicates
       4. Download missing XMLs using `SemaphoreSlim(MaxConcurrentXmlDownloads)` (default `2`, clamped `1..2`) into memory results
       5. Sequentially pass each downloaded XML (or download failure) through `UploadInvoiceXmlCommandHandler` (`IngestionSource.KsefApi`), isolating per-invoice errors
       6. `RecordChunkCheckpoint(...)` + `SaveChangesAsync()`
       7. For `Incremental` mode: update `KsefConfiguration.AdvanceSyncCursor(candidateTimestamp, utcNow)` ONLY up to safe point (`maxProcessedTimestamp` or chunk end if 0 errors; if a failure occurred in chunk, cap cursor before earliest failed invoice timestamp so next 15-min overlap retries it). For `Backfill`: update monotonic cursor only if chunk succeeded without failures and `chunkEndUtc` advances beyond existing cursor (never moves backwards).
   - `KsefSyncCoordinator` (singleton):
     - Holds `Channel<KsefSyncWorkItem>` (bounded capacity `4`), `SemaphoreSlim(1, 1)` single-flight lock, and live in-memory `KsefSyncStatusDto` snapshot synchronized with DB.
     - Rejects concurrent `EnqueueBackfillAsync` / `EnqueueIncrementalAsync` with `DomainErrors.KsefApi.SyncAlreadyRunning` (`409 Conflict`).
     - Provides `TryRunScheduledIncrementalAsync` used by `KsefSyncJob` (skips cleanly if lock busy or `AutoSyncEnabled == false` or `NotConfigured`).
   - `KsefSyncBackgroundWorker : BackgroundService`:
     - On startup: resolves unfinished runs (`Queued`/`Running`), marks interrupted `Incremental` runs `Failed`, re-enqueues interrupted `Backfill` runs, then processes `Channel.Reader` items sequentially under the single-flight lock.
   - `HangfireKsefScheduleUpdater : IKsefScheduleUpdater`:
     - Updates recurring job `"ksef-sync-job"` (`SyncIntervalMinutes` converted to cron, e.g., `*/15 * * * *` or interval-aware cron expression; if `autoSyncEnabled == false`, still keeps safe no-op or removes/updates cron cleanly while `KsefSyncJob` enforces `AutoSyncEnabled` at runtime).

### 2.5 Presentation (`src/Profitics.Web`)
1. **REST API:**
   - New `KsefSyncApiController` (`[Route("api/ksef/sync")]`):
     - `GET /api/ksef/sync/status` -> `200 OK` (`KsefSyncStatusDto`)
     - `POST /api/ksef/sync/backfill` (JSON body `{ fromDate, toDate, preset }`) -> `202 Accepted` (`KsefSyncStatusDto`), `400`, `409`
     - `POST /api/ksef/sync/incremental` -> `202 Accepted` (`KsefSyncStatusDto`), `400`, `409`
     - `GET /api/ksef/sync/logs?take=20` -> `200 OK` (`IReadOnlyList<KsefSyncLogDto>`)
   - Existing `KsefApiController` (`/api/v1/ksef/sync`, `/api/v1/ksef/logs`) preserved for backwards compatibility.
2. **MVC & UI (`SettingsController`, `UploadsController`, `Views/Shared/_KsefSyncPanel.cshtml`, `PolishUiFormatter`):**
   - Add `KsefSyncPanelViewModel` embedded in both `KsefSettingsViewModel` (`/Settings/Ksef`) and `UploadsViewModel` (`/Uploads`).
   - `_KsefSyncPanel.cshtml`:
     - **„Sprawdź nowe teraz”** button (`POST /api/ksef/sync/incremental`, with MVC POST fallback `SyncIncremental` + `[ValidateAntiForgeryToken]`).
     - **„Pobierz historię z KSeF”** form with preset buttons/select (`1 miesiąc`, `3 miesiące`, `6 miesięcy`, `12 miesięcy`) + custom `Data od` / `Data do` inputs (`POST /api/ksef/sync/backfill`, with MVC POST fallback `StartBackfill` + `[ValidateAntiForgeryToken]`).
     - Live status banner + progress bar (`aria-valuenow`, active window `dd.MM.yyyy – dd.MM.yyyy`, counters `Pobrane`, `Nowe`, `Pominięte`, `Błędy`, `Kursor KSeF`) driven by lightweight vanilla JS `fetch('/api/ksef/sync/status')` polling every `2000 ms` **only when `isRunning === true`**, stopping automatically on completion and refreshing the logs table.
     - Updated logs table showing `Tryb` (`Historia (Backfill)` / `Przyrostowa`), `Zakres`, `Status` (incl. `W kolejce`, `W trakcie`, `Przerwana`), `Pobrano`, `Nowe`, `Duplikaty`, `Błędy`.

---

## 3. Security, Concurrency & Resilience Checklist

- [x] Plaintext KSeF tokens/passwords never logged or exposed in sync status/logs.
- [x] `409 Conflict` enforced by both `SemaphoreSlim(1, 1)` and active DB run check.
- [x] MVC fallback POST actions carry `[ValidateAntiForgeryToken]`; all `/api/ksef/sync/*` endpoints inherit global `RequireAuthenticatedUser` + `MustChangePasswordMiddleware`.
- [x] `429 Retry-After` + exponential backoff + max 2 concurrent XML downloads + sequential `AppDbContext` writes.
- [x] Per-invoice errors isolated without aborting backfill.

---

## 4. Compatibility & Risks

- **Existing tests (`SyncKsefInvoicesCommandHandlerTests`, `KsefHttpClientTests`, `WebApiAndDemoSeederIntegrationTests`):** All existing constructor overloads/methods (`IKsefClient.FetchIncomingInvoicesAsync`, `KsefSyncLog.Start/Complete`, `POST /api/v1/ksef/sync`) remain compatible so existing tests do not break.
- **Background worker in `WebApplicationFactory` tests:** `KsefSyncBackgroundWorker` should tolerate `Hangfire:Enabled = false` and clean/empty DBs gracefully (never throwing unhandled startup exceptions if DB is empty or test cancels immediately).
