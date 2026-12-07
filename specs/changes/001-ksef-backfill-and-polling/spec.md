# Feature Specification — `001-ksef-backfill-and-polling`

| Metadata | Value |
| :--- | :--- |
| **Change ID** | `001-ksef-backfill-and-polling` |
| **Status** | `IN_PROGRESS` *(Approved 2026-12-07 with 4 confirmed refinements)* |
| **Workflow** | `sdd-feature` |
| **Author / Orchestrator** | Principal Architect & SDD Transformation Orchestrator |
| **Created** | `2026-12-07` |
| **Impacted Baseline** | [`specs/baseline/02-ksef-and-ingestion.md`](../../baseline/02-ksef-and-ingestion.md) |
| **Related ADR** | [`specs/adr/0005-ksef-async-channel-and-incremental-cursor.md`](../../adr/0005-ksef-async-channel-and-incremental-cursor.md) |

---

## 1. Problem Statement & Business Context

Currently, Profitics' KSeF 2.0 synchronization (`SyncKsefInvoicesCommandHandler`, `KsefHttpClient`, `KsefSyncJob`) suffers from five production gaps:
1. **No multi-month historical backfill:** Sync defaults to `Now - 30 days` on initial run, executes synchronously inside the HTTP request, and has no 30-day window chunking or restartable checkpoints (KSeF API metadata queries enforce bounded date windows and pagination).
2. **Unsafe sync cursor:** Incremental sync derives `sinceUtc` from local `KsefSyncLog.CompletedAtUtc` minus 5 minutes rather than a persistent KSeF acceptance/invoicing cursor (`LastSyncedKsefTimestampUtc`) with a 15-minute overlap buffer.
3. **Wasteful XML downloading & no error isolation:** `KsefHttpClient.FetchIncomingInvoicesAsync` downloads every XML payload before checking `dbo.Invoices` and aborts the entire sync on the first failed invoice download.
4. **Ignored configuration settings & no concurrency guard:** `KsefConfiguration.AutoSyncEnabled` and `SyncIntervalMinutes` are ignored by `KsefSyncJob` and `SaveKsefConfigurationCommandHandler`; concurrent manual sync and Hangfire runs are not protected by a single-flight lock (`409 Conflict`).
5. **No live progress / `429` throttling guarantees:** Users cannot monitor multi-month backfill progress in real time, and `KsefHttpClient` has no explicit `429 Retry-After` + bounded XML download concurrency control.

---

## 2. Scope

### In Scope
- Historical KSeF purchase invoice (`Subject2`) backfill up to 12+ months (presets `1 miesiąc`, `3 miesiące`, `6 miesięcy`, `12 miesięcy`, plus custom date range; max 730 days per run) accessible from both `/Settings/Ksef` and `/Uploads`.
- Chronological chunking into `<= 30`-day windows with full pagination (`pageOffset`/`pageSize=100`, `hasMore`) and database checkpoints per completed chunk (automatic resume on app restart).
- Asynchronous background execution via `Channel<KsefSyncWorkItem>` + `BackgroundService` (`202 Accepted` on trigger endpoints).
- Persistent monotonic cursor `KsefConfiguration.LastSyncedKsefTimestampUtc` based strictly on KSeF acceptance/invoicing timestamp (`dateType = "Invoicing"` / `permanentStorageDate` / `invoicingDate` / `invoicingTimestamp` / `acquisitionDate` / `acquisitionTimestamp`), **never** invoice `IssueDate` (`P_1`), queried with a **15-minute overlap buffer** `[LastSyncedKsefTimestampUtc - 15 min, UtcNow]`.
- Metadata-first polling with single batch DB lookup (`GetExistingKsefNumbersAsync`) and XML download strictly for missing `KsefReferenceNumber`s.
- Conditional `KsefSyncJob` (`AutoSyncEnabled == true` + configured KSeF + dynamic `SyncIntervalMinutes` schedule sync) and manual **"Sprawdź nowe teraz"** button.
- Single-flight lock (`SemaphoreSlim(1, 1)` + DB active-state check) returning `409 Conflict` on duplicate interactive requests.
- Explicit HTTP `429 Retry-After` handling, exponential backoff on transient failures, and max 2 concurrent XML downloads.
- Per-invoice error isolation (one broken invoice logs error and increments `FailedCount` without aborting remaining invoices/chunks).
- `GET /api/ksef/sync/status`, conditional live UI progress polling (every 2s while running), and updated logs table (`Backfill` vs `Incremental`).

### Out of Scope
- Outgoing sales invoice (`Subject1`) synchronization from KSeF.
- Multi-replica distributed SQL locking (`sp_getapplock`) — Profitics runs as a single-instance modular monolith (documented in ADR-0005).
- Cancelling an in-flight backfill from UI (cancellation token fires on host shutdown; chunk checkpoint preserves progress for resume).

---

## 3. Requirements Catalog

| ID | Type | Priority | Description |
| :--- | :--- | :--- | :--- |
| `REQ-KSEF-SYNC-01` | Functional | Must | Historical backfill trigger in UI (`/Settings/Ksef` & `/Uploads`: „Pobierz historię z KSeF” with presets `1m`, `3m`, `6m`, `12m` + custom date range) and `POST /api/ksef/sync/backfill` (`202 Accepted`). |
| `REQ-KSEF-SYNC-02` | Functional | Must | Chronological 30-day window chunking and complete metadata pagination (`pageOffset`, `pageSize=100`, `hasMore`) querying `Subject2` + `dateType = "Invoicing"`. |
| `REQ-KSEF-SYNC-03` | Functional | Must | Asynchronous background execution (`Channel<T>` + `BackgroundService`) with per-chunk DB checkpoints (`LastCompletedChunkEndUtc`, `CompletedChunks`, counters) and automatic restart resume for interrupted backfill runs. |
| `REQ-KSEF-SYNC-04` | Functional | Must | Persistent monotonic cursor `LastSyncedKsefTimestampUtc` based strictly on KSeF acceptance/invoicing timestamp (never `P_1` `IssueDate`) and incremental `[cursor - 15 min, UtcNow]` window (30d fallback if null, auto-chunked if >30d elapsed). |
| `REQ-KSEF-SYNC-05` | Functional | Must | Metadata-first deduplication: fetch metadata first, batch-check `KsefReferenceNumber`s in `dbo.Invoices`, download XMLs only for missing items (0 XML downloads when nothing new). |
| `REQ-KSEF-SYNC-06` | Functional | Must | Conditional auto-polling (`KsefSyncJob` executes only when `AutoSyncEnabled == true` & configured; `SyncIntervalMinutes` dynamically updates Hangfire cron) + manual UI button „Sprawdź nowe teraz” (`POST /api/ksef/sync/incremental`). |
| `REQ-KSEF-SYNC-07` | Non-Functional | Must | Single-flight concurrency lock (`SemaphoreSlim(1,1)` + DB active-run check): backfill and polling never execute concurrently; interactive duplicate trigger returns `409 Conflict` / Polish UI warning; scheduled job skips gracefully. |
| `REQ-KSEF-SYNC-08` | Non-Functional | Must | Rate-limit & transient resilience: honor HTTP `429 Retry-After` (delta & HTTP-date), exponential backoff with jitter on `5xx`/`408`, and bounded XML download concurrency (max 2 concurrent HTTP downloads). |
| `REQ-KSEF-SYNC-09` | Non-Functional | Must | Per-invoice error isolation: single download, parse, storage, or DB error logs sanitized warning, increments `FailedCount`, and continues remaining invoices/chunks (`PartiallyFailed` on mixed outcome; incremental cursor does not advance past failed items). |
| `REQ-KSEF-SYNC-10` | Functional | Must | Live progress & history UI: `GET /api/ksef/sync/status`, conditional UI polling (only while `IsRunning == true`) showing active chunk window and `pobrane / pominięte / błędy`, plus logs table distinguishing `Backfill` vs `Incremental`. |

---

## 4. Acceptance Criteria (Given / When / Then)

### `REQ-KSEF-SYNC-01`: Historical Backfill UI & API Trigger
- **Given** KSeF is configured (`ConnectionStatus != NotConfigured`) and no sync is currently active
- **When** the user selects preset `12 miesięcy` (or a valid custom `fromDate <= toDate <= today`, span `<= 730` days) and submits „Pobierz historię z KSeF” (or calls `POST /api/ksef/sync/backfill`)
- **Then** the server enqueues a `Backfill` job, returns HTTP `202 Accepted` with the created `KsefSyncLog.Id` and initial `Queued` status without blocking on KSeF HTTP calls; if KSeF is `NotConfigured`, it returns `400 Bad Request` (`KsefApi.NotConfigured`); if `fromDate > toDate` or span `> 730` days, it returns `400 Bad Request` validation error.

### `REQ-KSEF-SYNC-02`: 30-Day Chunking & Full Pagination
- **Given** a backfill range of `2026-01-01T00:00:00Z` to `2026-04-15T23:59:59Z` (105 days) and a KSeF API returning `hasMore = true` across 3 metadata pages inside one chunk
- **When** the sync engine processes the range
- **Then** the range is split chronologically into `<= 30`-day windows (`Jan 1..Jan 31`, `Jan 31..Mar 2`, `Mar 2..Apr 1`, `Apr 1..Apr 15`), and each window requests `POST invoices/query/metadata` with `subjectType = "Subject2"`, `dateRange.dateType = "Invoicing"`, and loops `pageOffset = 0, 1, 2...` (`pageSize = 100`) until `hasMore == false` or empty page (safety cap: 500 pages/chunk).

### `REQ-KSEF-SYNC-03`: Async `Channel<T>` Execution, Checkpoints & Restart Resume
- **Given** a 4-chunk backfill where chunks 1 and 2 have finished and persisted `LastCompletedChunkEndUtc` and cumulative counters (`FetchedCount`, `ImportedCount`, `SkippedDuplicateCount`, `FailedCount`, `ResumeAttemptCount`) in `dbo.KsefSyncLogs`
- **When** the application restarts before chunk 3 finishes (leaving the log in `Running` or `Queued` status)
- **Then** `KsefSyncBackgroundWorker` detects the unfinished `Backfill` log on startup: if `ResumeAttemptCount < 3`, it increments `ResumeAttemptCount` and resumes from `[LastCompletedChunkEndUtc, RequestedToUtc]` without re-querying chunks 1–2; if `ResumeAttemptCount >= 3` or the run failed with KSeF auth error (`401`/`403`), it marks the run `Failed` to prevent infinite restart loops. Interrupted `Incremental` runs are marked `Failed` with a clear restart reason (`"Synchronizacja przyrostowa została przerwana przez restart aplikacji."`).

### `REQ-KSEF-SYNC-04`: Monotonic KSeF Cursor & 15-Minute Overlap Buffer
- **Given** `KsefConfiguration.LastSyncedKsefTimestampUtc = 2026-12-06T10:00:00Z` and an invoice whose `IssueDate` (`P_1`) is `2026-11-20` but whose KSeF acceptance timestamp (`invoicingDate` / `permanentStorageDate`) is `2026-12-06T10:05:00Z`
- **When** an incremental sync runs at `2026-12-06T10:15:00Z`
- **Then** the engine queries KSeF with `dateType = "Invoicing"` from `2026-12-06T09:45:00Z` (`cursor - 15 min`) to `2026-12-06T10:15:00Z`, captures the delayed invoice despite its older `P_1` date, and advances `LastSyncedKsefTimestampUtc` monotonically (never backwards; advances only to the max processed KSeF timestamp or window `untilUtc` when zero errors occurred).

### `REQ-KSEF-SYNC-05`: Metadata-First Deduplication
- **Given** KSeF metadata returns 50 items for an incremental window, of which 47 `KsefReferenceNumber`s already exist in `dbo.Invoices`
- **When** the sync engine processes the window
- **Then** it executes a batch DB lookup (`GetExistingKsefNumbersAsync`) on the 50 numbers, skips all 47 (`SkippedDuplicateCount += 47`), and calls `DownloadInvoiceXmlAsync` **only 3 times**; if 0 new numbers exist, `DownloadInvoiceXmlAsync` receives **0 calls**.

### `REQ-KSEF-SYNC-06`: Conditional Scheduled Job & „Sprawdź nowe teraz”
- **Given** `KsefConfiguration` has `AutoSyncEnabled = false`
- **When** Hangfire invokes `KsefSyncJob.ExecuteAsync`
- **Then** `KsefSyncJob` returns immediately without querying KSeF or writing a `KsefSyncLog`; when `AutoSyncEnabled = true` and `SyncIntervalMinutes` is updated (e.g. `30`), Hangfire's `ksef-sync-job` schedule is updated accordingly; clicking **„Sprawdź nowe teraz”** triggers `POST /api/ksef/sync/incremental` immediately regardless of `AutoSyncEnabled`.

### `REQ-KSEF-SYNC-07`: Single-Flight Concurrency Lock (`409 Conflict`)
- **Given** a `Backfill` sync is currently `Running` (or `Queued`)
- **When** a user clicks „Sprawdź nowe teraz” or sends `POST /api/ksef/sync/incremental` or `POST /api/ksef/sync/backfill`
- **Then** the API returns HTTP `409 Conflict` (`ProblemDetails` with `errorCode: "KsefApi.SyncAlreadyRunning"`), the UI shows a Polish warning message without starting a second run, and any concurrent `KsefSyncJob` tick skips gracefully.

### `REQ-KSEF-SYNC-08`: HTTP `429 Retry-After` & Bounded XML Concurrency
- **Given** KSeF returns `HTTP 429 TooManyRequests` with `Retry-After: 2` followed by `200 OK`, and 10 missing invoices require XML download
- **When** `KsefHttpClient` + `KsefSyncEngine` execute the downloads
- **Then** the resilience handler waits at least the `Retry-After` duration before retrying, and at most **2** XML HTTP requests run concurrently at any moment (`SemaphoreSlim(2, 2)`), while EF Core persistence executes sequentially to protect `AppDbContext` thread safety.

### `REQ-KSEF-SYNC-09`: Per-Invoice Error Isolation
- **Given** a chunk contains 5 missing invoices and downloading or parsing invoice #2 fails (`500` or malformed XML)
- **When** `KsefSyncEngine` processes the chunk
- **Then** invoice #2 increments `FailedCount` and records a sanitized message (`KsefNumber: error`), invoices #1, #3, #4, #5 still import normally, subsequent chunks continue, and final `Status` is `PartiallyFailed` (or `Failed` if 0 imported and 0 skipped). In `Incremental` mode, if `FailedCount > 0`, `LastSyncedKsefTimestampUtc` does NOT advance past the failed item (advances at most to `minFailedTimestamp - 1ms` or remains unchanged so the next 15-min overlap run retries it).

### `REQ-KSEF-SYNC-10`: Live Status API, Conditional UI Polling & Updated Logs
- **Given** a user opens `/Settings/Ksef` or `/Uploads` while a sync is running
- **When** the page loads or the user starts a backfill / incremental check
- **Then** the UI polls `GET /api/ksef/sync/status` every 2 seconds **only** while `isRunning == true`, displays the active mode (`Backfill` vs `Incremental`), chunk progress bar (`CompletedChunks / TotalChunks`), current chunk window, and counters (`pobrane / pominięte / błędy`), stops polling as soon as `isRunning == false`, and refreshes the history table showing `Tryb` (`Historia` / `Przyrostowa`), `Status`, `Zakres dat`, `Pobrano`, `Nowe`, `Duplikaty`, `Błędy`.

---

## 5. Edge Cases & Error Handling

| Scenario | Expected Behavior / Error Code / HTTP Status / UI Message |
| :--- | :--- |
| KSeF `NotConfigured` when triggering backfill/incremental | `KsefApi.NotConfigured` -> HTTP `400` (`ProblemDetails`) / UI button disabled + warning banner |
| Sync already queued or running | `KsefApi.SyncAlreadyRunning` -> HTTP `409 Conflict` / Polish UI alert |
| Invalid backfill dates (`from > to`, future `from`, span `> 730` days) | `KsefApi.InvalidDateRange` -> HTTP `400 Bad Request` |
| Backfill runs in `Token` or `XadesCertificate` mode while `ConnectionStatus == Error` (saved but not yet tested) | `DynamicKsefClient` MUST route to `KsefHttpClient` whenever credentials exist in DB (`EncryptedToken` or `CertificateBlobPath`), never silently falling back to `LocalKsefClient`; connection/auth failures return an explicit error and update `KsefConfiguration.LastErrorMessage`. |
| Downtime > 30 days between incremental polls | `[LastSyncedKsefTimestampUtc - 15m, UtcNow]` exceeds 30 days -> automatically chunked into `<= 30`-day windows just like backfill. |
| Empty chunk (0 metadata items) | Chunk checkpoint still advances `LastCompletedChunkEndUtc` and `CompletedChunks++`; 0 XML downloads executed. |
| Duplicate `KsefReferenceNumber` across adjacent 15-min overlap windows | Filtered out during metadata-first batch lookup (`SkippedDuplicateCount++`, 0 redundant XML downloads). |
| Backfill completes for historical window older than current `LastSyncedKsefTimestampUtc` | Cursor `LastSyncedKsefTimestampUtc` is monotonic (`max(existing, newTimestamp)`), so historical backfill NEVER moves the incremental cursor backwards. |
| Application restarts while `Incremental` run was `Running` | Interrupted `Incremental` logs on startup are marked `Failed` (`"Synchronizacja przerwana przez restart aplikacji."`) so the next `KsefSyncJob` re-runs safely from `LastSyncedKsefTimestampUtc - 15m`; interrupted `Backfill` logs are auto-resumed from `LastCompletedChunkEndUtc`. |
| `pageOffset` infinite loop protection | Pagination terminates if `hasMore == false`, returned item count is `0`, or `pageOffset >= 500` (logs warning). |

---

## 6. Approved Decisions (Closed)

1. **Maximum backfill date span:** Approved at **730 days (24 months)**.
2. **XML download concurrency limit:** Approved **`MaxConcurrentXmlDownloads = 2`** (configurable in `KsefOptions`, clamped `1..4`, default `2`).
3. **`DynamicKsefClient` routing:** Approved for **both** `Token` and `XadesCertificate` DB credentials — never silently fall back to `LocalKsefClient` when credentials exist in DB (even when `ConnectionStatus == Error`). On connection/auth failure, return explicit error and update `KsefConfiguration.LastErrorMessage`.
4. **Startup recovery circuit breaker:** Approved — auto-resume interrupted `Backfill` up to **3 times** (`ResumeAttemptCount`), immediately mark `Failed` on `401`/`403` auth errors or `>= 3` resumes, and mark interrupted `Incremental` runs as `Failed` with a clear Polish restart message.
