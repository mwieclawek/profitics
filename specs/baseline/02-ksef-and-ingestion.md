# Baseline 02 — KSeF Configuration, XML Ingestion & Sync Pipeline

- **Baseline Status:** Synchronized with code (`2026-12-15`, post-Change `003-azure-free-tier-readiness`)
- **Key Files:** `KsefConfiguration.cs`, `KsefSyncLog.cs`, `KsefSyncMode.cs`, `SyncStatus.cs`, `KsefHttpClient.cs`, `KsefAuthTokenProvider.cs`, `KsefAuthProtocolHelper.cs`, `KsefConnectionTester.cs`, `DynamicKsefClient.cs`, `LocalKsefClient.cs`, `KsefDateWindowChunker.cs`, `KsefSyncHeartbeatContext.cs`, `KsefSyncEngine.cs`, `KsefSyncCoordinator.cs`, `KsefSyncBackgroundWorker.cs`, `KsefSyncLogRepository.cs`, `HangfireKsefScheduleUpdater.cs`, `KsefXmlParser.cs`, `KsefXadesSigner.cs`, `UploadInvoiceXmlCommandHandler.cs`, `CancelKsefSyncCommandHandler.cs`, `RunDailyCronSyncCommandHandler.cs`, `KsefSyncJob.cs`, `SettingsController.cs`, `UploadsController.cs`, `KsefSyncApiController.cs`, `CronApiController.cs`, `KsefApiController.cs`, `KsefSettingsApiController.cs`, `_KsefSyncPanel.cshtml`

---

## 1. KSeF Settings & Credential Management (`dbo.KsefConfigurations`)

- **Singleton entity (`Id = 1`):** `CompanyNip` (`Nip`), `Environment` (`Test = 1`, `Demo = 2`, `Production = 3`), `AuthMode` (`Token = 1`, `XadesCertificate = 2`), `EncryptedToken`, `TokenLast4`, `CertificateBlobPath` (container `ksef-certificates`), `EncryptedCertificatePassword`, `AutoSyncEnabled`, `SyncIntervalMinutes` (`5..1440`), `ConnectionStatus` (`NotConfigured = 0`, `Connected = 1`, `Error = 2`), `LastConnectionTestAtUtc`, `LastErrorMessage`, **`LastSyncedKsefTimestampUtc`** (monotonic KSeF acceptance cursor), `UpdatedAtUtc`.
- **KSeF API 2.0 Base URLs (`KsefConfiguration.GetBaseUrl()`):**
  - `Test`: `https://api-test.ksef.mf.gov.pl/api/v2`
  - `Demo`: `https://api-demo.ksef.mf.gov.pl/api/v2`
  - `Production`: `https://api.ksef.mf.gov.pl/api/v2`
- **Schedule Synchronization:** `SaveKsefConfigurationCommandHandler` (and startup recovery) invokes `HangfireKsefScheduleUpdater.SyncSchedule(AutoSyncEnabled, SyncIntervalMinutes)` to keep Hangfire's `ksef-sync-job` aligned with DB settings.
- **Connection Testing (`POST /Settings/Ksef/Test` & `POST /api/settings/ksef/test`):** `KsefConnectionTester` verifies challenge + XAdES or encrypted token and updates `ConnectionStatus`.
- **UI & API Endpoints:**
  - MVC: `GET/POST /Settings/Ksef`, `POST /Settings/Ksef/Test`, `POST /Settings/Ksef/StartBackfill`, `POST /Settings/Ksef/CheckNow`
  - REST API: `GET/PUT /api/settings/ksef`, `POST /api/settings/ksef/test`

---

## 2. KSeF API 2.0 Client, Async Backfill & Metadata-First Incremental Polling

- **Routing (`DynamicKsefClient`):** Serializes and caches per-scope resolution (`SemaphoreSlim(1, 1)`) so bounded concurrent XML downloads never touch scoped `AppDbContext` concurrently, and logs the resolved client/environment/auth mode at `Information`. Whenever credentials exist in `dbo.KsefConfigurations` (`HasStoredCredentials()` for either `Token` or `XadesCertificate`), routes unconditionally to `KsefHttpClient` (even if `ConnectionStatus == Error`). `LocalKsefClient` is only used when no DB credentials exist and `Ksef:Mode != "Http"`.
- **Resilience (`KsefStorageModuleExtensions.ConfigureKsefResilience`):** Configured on both `"KsefAuth"` and `KsefHttpClient` with 30s attempt timeout, 3m total timeout, exponential backoff with jitter (`MaxRetryAttempts = 4`), explicit **`HTTP 429 Retry-After`** (`Delta` & `Date`) delay generator, `Retry.OnRetry` + `KsefRetryHeartbeatHandler` progress heartbeats before/after retry sleeps, and no retries on `401`/`403` (`DomainErrors.KsefApi.AuthenticationFailed`).
- **KSeF API 2.0 Split Operations (`KsefHttpClient`):**
  - `QueryInvoiceMetadataAsync(sinceUtc, untilUtc)`: Paginates `POST invoices/query/metadata` (`subjectType = "Subject2"`, configurable `KsefOptions.QueryDateType` defaulting to `"PermanentStorage"` with `"Invoicing"` override, `pageSize = 100`, up to 500 pages/window), normalizes timestamps via `PolishTimeHelper.EnsureUtc`, fails safely when `isTruncated = true` with `hasMore = false` (guarding against cursor loss on 10k-limit truncation), emits safe `Information` diagnostics (URL, `dateType`, range, HTTP status, counts), and parses `permanentStorageDate` / `invoicingDate` / `invoicingTimestamp` / `acquisitionDate` / `acquisitionTimestamp`.
  - `DownloadInvoiceXmlAsync(ksefNumber)`: Fetches raw XML via `GET invoices/ksef/{ksefNumber}` and emits progress heartbeat.
- **Async Queue, Single-Flight Lock, Watchdog & Recovery (`KsefSyncCoordinator` + `KsefSyncBackgroundWorker` + `KsefSyncEngine`):**
  - **Chunking:** `KsefDateWindowChunker` splits ranges (up to 730 days per backfill) into chronological `<= 30`-day windows.
  - **Metadata-First Deduplication:** `KsefSyncEngine` queries metadata first, performs batch DB deduplication via `IInvoiceRepository.GetExistingKsefNumbersAsync` (in `<= 500`-item SQL chunks), and downloads XMLs only for missing `KsefReferenceNumber`s in bounded batches (`KsefOptions.MaxConcurrentXmlDownloads`, default `2`, clamped `1..4`) with per-batch `UpdatedAtUtc` heartbeats.
  - **Error Isolation, Watchdog & Zero Zombie Guarantees:** `UploadInvoiceXmlCommandHandler` runs sequentially per item; individual failures increment `FailedCount` without aborting remaining items/chunks, and incremental cursor advancement never moves past an unrecovered failure (`LastSyncedKsefTimestampUtc` advances monotonically). Both `TryRunScheduledIncrementalAsync` and `ExecuteQueuedItemAsync` handle exceptions and unexpected cancellations cleanly (`try/catch/finally`), `KsefSyncBackgroundWorker` isolates queue-item failures to keep its channel loop alive, and `CleanupStaleRunsAsync` automatically resets abandoned `Queued`/`Running` records exceeding `KsefOptions.StaleRunTimeoutMinutes` (default `10` min without heartbeat).
  - **Checkpoints & Restart Circuit Breaker:** `KsefSyncLog` persists per-chunk checkpoints (`LastCompletedChunkEndUtc`, `CompletedChunks`, `TotalChunks`, `FailedCount`, `ResumeAttemptCount`). On startup, `KsefSyncBackgroundWorker` auto-resumes interrupted `Backfill` runs up to `MaxAutoResumeAttempts = 3` (failing after 3 attempts or `401`/`403` auth errors) and marks interrupted `Incremental` runs (both `Queued` and `Running`) as `Failed`.
  - **Single-Flight Lock, Synchronous Cloud Cron & Manual Cancel:** `SemaphoreSlim(1, 1)` + DB `GetUnfinishedRunsAsync()` prevents concurrent backfill/polling (`409 Conflict` `KsefApi.SyncAlreadyRunning` for API/UI/cron; graceful skip for scheduled `KsefSyncJob`). `RunIncrementalSyncNowAsync` (invoked synchronously by `RunDailyCronSyncCommandHandler` -> `POST /api/cron/daily-sync`) shares the exact same lock for scale-to-zero cloud cron callers without Hangfire (`Hangfire:Enabled=false`), skipping KSeF safely when unconfigured. `CancelActiveRunAsync` cancels active tokens and marks unfinished runs `SyncStatus.Cancelled`.
- **Endpoints & Live UI (`_KsefSyncPanel.cshtml` on `/Settings/Ksef` and `/Uploads`):**
  - `GET /api/ksef/sync/status`, `POST /api/ksef/sync/backfill` (`202 Accepted`), `POST /api/ksef/sync/incremental` (`202 Accepted`), `POST /api/ksef/sync/cancel` (`200 OK`), `GET /api/ksef/sync/logs` (legacy `/api/v1/ksef/sync` and `/api/v1/ksef/logs` preserved; `/Uploads/SyncKsef` routed to `StartKsefIncrementalSyncCommand`).
  - UI renders backfill presets (`1m`, `3m`, `6m`, `12m`) + custom date range, single unified „Sprawdź nowe teraz” button (duplicate top-right button removed from `Uploads/Index.cshtml`), „Anuluj / Resetuj” cancel button during active syncs, live progress bar with conditional 2s polling (only while `isRunning == true`), and logs table showing `Backfill` vs `Incremental`.

---

## 3. Hardened KSeF XML Parser (`FA(2)` & `FA(3)`) & Ingestion Pipeline

- **`KsefXmlParser`:** Hardened `XmlReaderSettings` (`DtdProcessing.Prohibit`, `XmlResolver = null`, max 5 MB), `LocalName` traversal supporting `FA (2)` and `FA (3)`, 4-tier `DueDate` resolution, and line-price fallbacks.
- **`UploadInvoiceXmlCommandHandler`:** Enforces lowercase SHA-256 and `KsefNumber` idempotency, archives XML in `raw-invoices/{yyyy}/{MM}/{sha256}.xml`, categorizes via `ICategorizationEngine`, and commits via `IUnitOfWork`.

---

## 4. Baseline Requirements (`REQ-KSEF-*`, `REQ-KSEF-SYNC-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-KSEF-01` | Singleton KSeF configuration with encrypted secrets and live connection testing. | `KsefConfiguration.cs`, `SaveKsefConfigurationCommandHandler.cs`, `TestKsefConnectionCommandHandler.cs` |
| `REQ-KSEF-02` | Hardened XXE-safe `FA(2)`/`FA(3)` XML parsing with 4-tier due date and line-price fallbacks. | `KsefXmlParser.cs` |
| `REQ-KSEF-03` | Idempotent XML ingestion by `XmlSha256Hash` and `KsefNumber` with immutable raw XML archival. | `UploadInvoiceXmlCommandHandler.cs`, `InvoiceConfiguration.cs` |
| `REQ-KSEF-04` | KSeF API 2.0 challenge/XAdES/token authentication and `Subject2` / `Invoicing` queries. | `KsefAuthTokenProvider.cs`, `KsefAuthProtocolHelper.cs`, `KsefHttpClient.cs` |
| `REQ-KSEF-SYNC-01..10` | Async 30-day chunked backfill (up to 730d), metadata-first incremental polling with monotonic `LastSyncedKsefTimestampUtc` (`-15m` overlap), `409` single-flight lock, `429 Retry-After` resilience, max-2 concurrent XML downloads, startup recovery circuit breaker, and live UI/API status. | `KsefSyncEngine.cs`, `KsefSyncCoordinator.cs`, `KsefSyncBackgroundWorker.cs`, `KsefSyncApiController.cs`, `_KsefSyncPanel.cshtml` |
| `REQ-KSEF-SYNC-FIX-01..06` | Thread-safe scoped `DynamicKsefClient`, zero zombie runs (`try/catch/finally` + worker loop isolation + startup `Queued`/`Running` recovery), 10-min stale-run watchdog + heartbeats, `POST /api/ksef/sync/cancel` + UI „Anuluj / Resetuj”, unified `/Uploads` trigger, configurable `PermanentStorage`/`Invoicing` `QueryDateType` + `isTruncated` guard + safe diagnostics. | `DynamicKsefClient.cs`, `KsefSyncCoordinator.cs`, `KsefSyncBackgroundWorker.cs`, `KsefSyncHeartbeatContext.cs`, `KsefHttpClient.cs`, `KsefSyncApiController.cs`, `UploadsController.cs`, `Uploads/Index.cshtml`, `_KsefSyncPanel.cshtml` |

---

## 5. Known Technical Debt / Remaining Audited Items

1. **`KsefConnectionTester` vs `KsefAuthTokenProvider` flag:** `KsefConnectionTester` passes `allowChallengeOnlyWhenTokenEndpointMissing: true`, whereas `KsefAuthTokenProvider` passes `false`.
2. **Legacy synchronous `SyncKsefInvoicesCommandHandler`:** Still preserved for `POST /api/v1/ksef/sync` backwards compatibility (`/Uploads/SyncKsef` now delegates to `StartKsefIncrementalSyncCommand` via `KsefSyncCoordinator`).
