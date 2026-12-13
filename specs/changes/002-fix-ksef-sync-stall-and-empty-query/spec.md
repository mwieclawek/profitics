# Change Specification: `002-fix-ksef-sync-stall-and-empty-query`

- **Change ID:** `002-fix-ksef-sync-stall-and-empty-query`
- **Workflow:** `sdd-bugfix`
- **Status:** `DONE`
- **Domain:** `KSeF`
- **Author:** `Antigravity`
- **Date:** `2026-12-09`
- **Baseline References:** [`specs/baseline/02-ksef-and-ingestion.md`](../../baseline/02-ksef-and-ingestion.md), [`specs/changes/001-ksef-backfill-and-polling/spec.md`](../001-ksef-backfill-and-polling/spec.md)

---

## 1. Problem Statement & Observed Production Symptoms

After deploying `001-ksef-backfill-and-polling` to live Docker (`profitics-web`), three production symptoms were observed on `/Uploads` against a live KSeF 2.0 `Production` account (NIP `8982334355`, `Token` auth, connection test HTTP `202` -> succeeded):

1. **Permanently stuck UI ("zombie job") on `Okno 0 / 1`:**
   - `/Uploads` permanently shows `Przyrostowa 09.11.2026, 01:15 – 09.12.2026, 01:15` on `Okno 0 / 1` (`Pobrane: 0`).
   - All action controls in [`_KsefSyncPanel.cshtml`](../../../src/Profitics.Web/Views/Shared/_KsefSyncPanel.cshtml) (`Sprawdź nowe teraz`, presets `1m–12m`, `Pobierz historię z KSeF`) stay permanently `disabled`, and starting a new sync returns HTTP `409 Conflict` indefinitely.
2. **Legacy top-right button bypasses coordinator & creates empty-range rows:**
   - The top-right `Synchronizuj z KSeF` button in [`Uploads/Index.cshtml`](../../../src/Profitics.Web/Views/Uploads/Index.cshtml#L14-L18) invokes `UploadsController.SyncKsef` -> legacy `SyncKsefInvoicesCommandHandler` outside `KsefSyncCoordinator`, appending `KsefSyncLog` rows with `RequestedFromUtc = null` / `RequestedToUtc = null` (`Zakres: —`) and `Pobrano: 0`.
3. **Apparent 0-invoice regression & KSeF 2.0 contract/observability gaps:**
   - Scheduled and manual runs appear to succeed with `0` invoices (`[LastCompletedRun - 5 min, utcNow]` on the legacy path) or silently stall before committing chunk checkpoints, while `KsefHttpClient` uses `dateType = "Invoicing"`, does not handle `isTruncated`, calls `.ToUniversalTime()` without `EnsureUtc`, and lacks structured `Information` diagnostics showing client type, URL, date range, HTTP status, and returned metadata count.

---

## 2. Verified Root Cause Analysis (RCA)

### Root Cause #1 — Concurrent `DbContext` Crash + Missing `catch` Leaves `KsefSyncLog` Stuck in `Running`
- **Where:**
  - [`KsefSyncEngine.cs:261-275`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncEngine.cs#L261-L275) (`DownloadMissingXmlsBoundedAsync`)
  - [`DynamicKsefClient.cs:45, 60`](../../../src/Profitics.Infrastructure/Ksef/DynamicKsefClient.cs#L60) (`ResolveClientAsync`)
  - [`KsefSyncCoordinator.cs:147-157`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncCoordinator.cs#L147-L157) (`TryRunScheduledIncrementalAsync`)
  - [`KsefSyncCoordinator.cs:242-245`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncCoordinator.cs#L242-L245) (`ExecuteQueuedItemAsync`)
  - [`KsefSyncBackgroundWorker.cs:36-39`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncBackgroundWorker.cs#L36-L39) (`ExecuteAsync`)
- **Live Evidence (`profitics-web` container logs):**
  - Production KSeF actually returned real invoices and downloaded XMLs (`GET https://api.ksef.mf.gov.pl/api/v2/invoices/ksef/8992860074-20261114-4249A4000000-B6` -> HTTP `200`, `5251577627-20261116-3F7118800217-B1` -> HTTP `200`).
  - Because `MaxConcurrentXmlDownloads = 2`, `DownloadMissingXmlsBoundedAsync` executes `_ksefClient.DownloadInvoiceXmlAsync` concurrently inside `Task.WhenAll(...)` on a single DI scope.
  - `DynamicKsefClient` (`Scoped`) calls `_configRepository.GetAsync(cancellationToken)` (`ResolveClientAsync`) inside every parallel `DownloadInvoiceXmlAsync` task, touching the single non-thread-safe scoped `AppDbContext` concurrently and throwing:
    `System.InvalidOperationException: A second operation was started on this context instance before a previous operation completed.`
  - `TryRunScheduledIncrementalAsync` wraps `engine.ExecuteRunAsync(...)` in `try { ... } finally { ClearLiveSnapshot(); }` with **no `catch` block** calling `MarkRunFailedSafelyAsync`. Thus run `f26baef3-7bc5-4428-921b-14fb621ca48f` remained in `Status = Running` (`CompletedChunks = 0`, `TotalChunks = 1`) in SQL Server forever, blocking all Hangfire ticks (`Skipping scheduled KSeF sync because run ... is active in DB`), returning `409 Conflict` on manual triggers, and permanently locking `_KsefSyncPanel.cshtml`.
  - **Secondary zombie vectors:**
    1. `KsefSyncBackgroundWorker.ExecuteAsync` lacks an inner per-item `try/catch` around `_coordinator.ExecuteQueuedItemAsync(...)`, so any unexpected exception can terminate the background channel consumer loop.
    2. `ExecuteQueuedItemAsync` catches `OperationCanceledException` and suppresses it without marking the DB `KsefSyncLog` as `Failed` / `Cancelled` when a non-graceful cancellation occurs.
    3. Runtime stalls without process restart never auto-recover (`StaleTimeoutMinutes` watchdog absent), and operators have no UI/API mechanism to cancel/reset a stalled run.

### Root Cause #2 — Duplicate Legacy `Synchronizuj z KSeF` Action Bypasses Coordinator
- **Where:**
  - [`Uploads/Index.cshtml:14-18`](../../../src/Profitics.Web/Views/Uploads/Index.cshtml#L14-L18)
  - [`UploadsController.cs:281-311`](../../../src/Profitics.Web/Controllers/UploadsController.cs#L281-L311) (`SyncKsef`)
  - [`SyncKsefInvoicesCommandHandler.cs:62-74`](../../../src/Profitics.Application/Invoices/Import/SyncKsefInvoicesCommandHandler.cs#L62-L74)
- **Mechanism:** The top-right button posts to `Uploads/SyncKsef` -> `SyncKsefInvoicesCommandHandler`, bypassing `KsefSyncCoordinator` entirely. It calls `KsefSyncLog.Start(startedAtUtc)` (leaving `RequestedFromUtc = null`, `RequestedToUtc = null` -> UI shows `Zakres: —`), ignores `KsefConfiguration.LastSyncedKsefTimestampUtc`, and queries only `[LastCompletedAtUtc - 5 min, UtcNow]` (observed in live logs: `2026-12-09T01:21:02 .. 2026-12-09T01:26:35Z` -> `0` invoices, `Status = Succeeded`).

### Root Cause #3 — KSeF 2.0 `git diff` Comparison & Query/Contract Hardening
- **Where:** [`KsefHttpClient.cs:68-77, 232-300`](../../../src/Profitics.Infrastructure/Ksef/KsefHttpClient.cs#L68-L77), [`KsefOptions.cs`](../../../src/Profitics.Infrastructure/Ksef/KsefOptions.cs)
- **`git diff 72b62f7..HEAD` Summary:**
  - Auth flow (`KsefAuthTokenProvider.cs`, `KsefAuthProtocolHelper.cs`): unchanged in protocol; `POST auth/ksef-token` returns `202` and test succeeds for `Production`.
  - Metadata request (`KsefHttpClient.cs:68-77`): request payload (`subjectType: "Subject2"`, `dateRange.dateType: "Invoicing"`, `"O"` UTC bounds, `pageOffset` / `pageSize = 100`) and response parser (`invoices` / `invoiceMetadataList` / `items`, `ksefNumber`) match pre-001 behavior and already accept `permanentStorageDate`, `invoicingDate`, `invoicingTimestamp`, `acquisitionDate`, `acquisitionTimestamp`.
- **Remaining Deficiencies in `KsefHttpClient`:**
  1. Hardcodes `dateType = "Invoicing"` instead of configurable `KsefOptions.QueryDateType` (CIRFMF KSeF v2 docs recommend `PermanentStorage` for incremental acquisition polling so backdated `Invoicing` dates or delayed KSeF persistence are never missed).
  2. Ignores `isTruncated` in KSeF v2 metadata responses (when `isTruncated == true` after reaching the 10,000-record window cap, `hasMore` can be `false` or pagination stops without warning/sub-splitting).
  3. Calls `parsedTs.ToUniversalTime()` at `KsefHttpClient.cs:296` instead of `PolishTimeHelper.EnsureUtc(parsedTs)`.
  4. Emits insufficient `Information`-level diagnostics (resolved client `LocalKsefClient` vs `KsefHttpClient`, HTTP method/URL, date range, `dateType`, HTTP status code, and returned metadata count) needed to troubleshoot empty queries in production without exposing secrets or tokens.

---

## 3. Scope

### In Scope
- Make `DynamicKsefClient` thread-safe under parallel XML downloads (`SemaphoreSlim` / serialized scoped config resolution without concurrent `AppDbContext` access).
- Guarantee zero zombie `Queued` / `Running` runs in `KsefSyncCoordinator` and `KsefSyncBackgroundWorker` (`try/catch/finally` in both scheduled and channel paths, consumer-loop survival on item exception, startup recovery for `Queued` and `Running`).
- Add a **stale-run watchdog** (configurable timeout, default `10` minutes without `UpdatedAtUtc` progress) so hung `Queued`/`Running` records are automatically failed and unblocked.
- Add **`POST /api/ksef/sync/cancel`** (`IKsefSyncCoordinator.CancelActiveRunAsync`) + **„Anuluj / Resetuj”** UI button in `_KsefSyncPanel.cshtml` when a sync is active.
- Remove duplicate/legacy sync execution path in `Uploads/Index.cshtml` top-right button (single unified path through `KsefSyncCoordinator`) and ensure `UploadsController.SyncKsef` cannot bypass the coordinator.
- Upgrade `KsefHttpClient` with configurable `QueryDateType` (`PermanentStorage` default, `Invoicing` supported), `isTruncated` detection/logging (and explicit warning/splitting hook), `PolishTimeHelper.EnsureUtc`, and safe `ILogger` `Information` telemetry (without tokens).
- Regression unit + Testcontainers integration tests for all bugfix requirements.

### Out of Scope
- Changing KSeF auth cryptography or XAdES certificate signing algorithms.
- Modifying EF Core database schema / adding new migrations (all required columns including `UpdatedAtUtc` and `SyncStatus.Cancelled` already exist in `KsefSyncLog`).
- Multi-tenant per-user KSeF configuration.

---

## 4. Requirements (`REQ-KSEF-SYNC-FIX-<NR>`)

| ID | Type | Priority | Requirement Summary |
| :--- | :--- | :--- | :--- |
| `REQ-KSEF-SYNC-FIX-01` | Functional | Must | Serialize/cache scoped KSeF configuration resolution in `DynamicKsefClient` so bounded parallel XML downloads (`MaxConcurrentXmlDownloads >= 2`) never trigger concurrent `AppDbContext` access (`InvalidOperationException`). |
| `REQ-KSEF-SYNC-FIX-02` | Reliability | Must | Guarantee `KsefSyncCoordinator` and `KsefSyncBackgroundWorker` mark any failed or unexpectedly cancelled run as `Failed`/`Cancelled` in `try/catch/finally` without killing the channel consumer loop, and recover orphaned `Queued` and `Running` runs on startup. |
| `REQ-KSEF-SYNC-FIX-03` | Reliability | Must | Enforce a stale-run watchdog timeout (`StaleRunTimeoutMinutes`, default `10` min based on `UpdatedAtUtc`) that automatically marks abandoned `Queued`/`Running` records as `Failed` so the UI and scheduler never stay blocked indefinitely. |
| `REQ-KSEF-SYNC-FIX-04` | Functional | Must | Provide `POST /api/ksef/sync/cancel` (`IKsefSyncCoordinator.CancelActiveRunAsync`) and a visible **„Anuluj / Resetuj”** button in `_KsefSyncPanel.cshtml` during active syncs to abort cancellation tokens and transition `Queued`/`Running` runs to `Cancelled`. |
| `REQ-KSEF-SYNC-FIX-05` | Functional | Must | Unify the `/Uploads` UI sync trigger so no button bypasses `KsefSyncCoordinator` or creates `KsefSyncLog` rows with `RequestedFromUtc = null` / `RequestedToUtc = null`. |
| `REQ-KSEF-SYNC-FIX-06` | Functional | Must | Harden `KsefHttpClient` for KSeF 2.0: configurable `QueryDateType` (`PermanentStorage` default, `Invoicing` supported), `isTruncated` detection/handling, `PolishTimeHelper.EnsureUtc`, and structured `Information` diagnostics (client type, URL, range, HTTP status, metadata count) with zero secret logging. |

---

## 5. Detailed Acceptance Criteria (Given / When / Then)

### `REQ-KSEF-SYNC-FIX-01`: Thread-Safe `DynamicKsefClient` Under Concurrent XML Downloads
- **Given** `KsefOptions.MaxConcurrentXmlDownloads = 2` (or higher) and KSeF metadata returns 4 missing invoices sharing one scoped `AppDbContext`
- **When** `KsefSyncEngine.ExecuteRunAsync` invokes `DownloadMissingXmlsBoundedAsync`
- **Then** `DynamicKsefClient` resolves `IKsefClient` thread-safely without overlapping `AppDbContext` calls, downloads all 4 XMLs without throwing `InvalidOperationException`, imports them, and updates the chunk checkpoint (`CompletedChunks = 1`).

### `REQ-KSEF-SYNC-FIX-02`: Zero Zombie Runs & Resilient Worker Loop
- **Given** an unhandled exception occurs inside `KsefSyncEngine.ExecuteRunAsync` during either `ExecuteQueuedItemAsync` (worker) or `TryRunScheduledIncrementalAsync` (Hangfire)
- **When** the exception unwinds out of execution
- **Then** the `catch`/`finally` handler persists `Status = Failed` with an error summary and `CompletedAtUtc`, clears live snapshot / releases `_singleFlightLock`, and leaves `KsefSyncBackgroundWorker` alive to process subsequent queued runs.
- **And Given** orphaned `Queued` or `Running` `Incremental` rows exist in SQL Server after an unclean process restart
- **When** `KsefSyncBackgroundWorker` runs startup recovery
- **Then** interrupted `Incremental` runs (both `Queued` and `Running`) are marked `Failed` with a restart message, while eligible `Backfill` runs respect `MaxAutoResumeAttempts`.

### `REQ-KSEF-SYNC-FIX-03`: Stale-Run Watchdog Self-Healing
- **Given** a `KsefSyncLog` row in `Queued` or `Running` state whose `UpdatedAtUtc` is older than `UtcNow - StaleRunTimeoutMinutes` (default `10` min) and no in-memory engine task is actively making progress
- **When** `GetStatusAsync`, `EnqueueBackfillAsync`, `EnqueueIncrementalAsync`, or `TryRunScheduledIncrementalAsync` inspects active runs
- **Then** the stale run is transitioned to `Status = Failed` with a stale-timeout explanation, unblocking `IsRunning = false` in `/api/ksef/sync/status` and allowing new syncs without manual SQL cleanup.

### `REQ-KSEF-SYNC-FIX-04`: Manual Cancel / Reset Endpoint & UI Control
- **Given** a `Queued` or `Running` sync run exists in memory or DB
- **When** a user clicks **„Anuluj / Resetuj”** in `_KsefSyncPanel.cshtml` (calling `POST /api/ksef/sync/cancel`)
- **Then** the coordinator signals cancellation for the active in-memory token source, transitions the active `Queued`/`Running` DB record to `Status = Cancelled`, clears live snapshot, releases the lock, and returns `200 OK` with updated `KsefSyncStatusDto` (`IsRunning = false`), immediately re-enabling panel buttons.

### `REQ-KSEF-SYNC-FIX-05`: Unified Coordinator Sync Path on `/Uploads`
- **Given** a user opens `/Uploads`
- **When** clicking the top-right sync button (or checking `_KsefSyncPanel.cshtml`)
- **Then** there is only one coordinator-backed incremental trigger path (`StartKsefIncrementalSyncCommand`), and `UploadsController.SyncKsef` does not write uncoordinated `RequestedFromUtc = null` rows.

### `REQ-KSEF-SYNC-FIX-06`: KSeF 2.0 Query Contract, `isTruncated`, `EnsureUtc` & Diagnostics
- **Given** KSeF 2.0 `POST /api/v2/invoices/query/metadata` returns real KSeF 2.0 JSON (`invoices`/`invoiceMetadataList`/`items`, `hasMore`, `isTruncated`, `permanentStorageDate`/`invoicingDate`/`acquisitionDate`)
- **When** `KsefHttpClient.QueryInvoiceMetadataAsync` executes
- **Then** it uses configured `QueryDateType` (`PermanentStorage` by default), normalizes all parsed timestamps via `PolishTimeHelper.EnsureUtc`, logs a warning and sub-splits/handles or fails safely if `isTruncated == true` prevents complete paging, and emits `Information` logs (resolved client name, target URL, `[sinceUtc, untilUtc]`, `dateType`, HTTP status, returned count) with zero tokens or certificates logged.

---

## 6. Edge Cases & Error Semantics

| Scenario | Expected Handling / Error Code | HTTP Status (API) |
| :--- | :--- | :--- |
| `POST /api/ksef/sync/cancel` when no run is active | Transitions gracefully / returns `KsefSyncStatusDto` with `IsRunning = false` (idempotent reset) or `404`/`200` | `200 OK` (idempotent) |
| Stale DB `Running` run (> 10 min since `UpdatedAtUtc`) while `_liveStatus` is null | Watchdog marks stale DB row `Failed` before conflict check and proceeds with new request | `202 Accepted` / `200 OK` |
| Live chunk still running legitimately (> 10 min total backfill, < 10 min since last chunk/page progress update) | Engine refreshes `UpdatedAtUtc` heartbeat per chunk & metadata page so active long runs are NOT prematurely killed | N/A (continues running) |
| KSeF 2.0 returns `isTruncated = true` and `hasMore = false` | Sub-divide window recursively (down to 1-second resolution) or return explicit truncation failure rather than silently advancing cursor | Logged Warning / `Failed` if unrecoverable |
| User clicks **„Anuluj / Resetuj”** during active XML downloads | Linked `CancellationToken` aborts HTTP calls cleanly; DB run marked `Cancelled` once | `200 OK` |

---

## 7. Open Decisions for Human Approval Gate

- [x] **Decision 1 (`QueryDateType` default):** Approved `"PermanentStorage"` as default in `KsefOptions.QueryDateType`, configurable to `"Invoicing"`.
- [x] **Decision 2 (Watchdog threshold):** Approved `StaleRunTimeoutMinutes = 10` with `UpdatedAtUtc` heartbeat refreshed on every metadata page, every XML download batch, and before & after `429 Retry-After` waits.
- [x] **Decision 3 (Top-right button in `Uploads/Index.cshtml`):** Approved complete removal of the duplicate top-right `Synchronizuj z KSeF` form from [`Uploads/Index.cshtml`](../../../src/Profitics.Web/Views/Uploads/Index.cshtml#L14-L18), keeping the single **„Sprawdź nowe teraz”** button inside `_KsefSyncPanel.cshtml`, and rerouting `UploadsController.SyncKsef` to `StartKsefIncrementalSyncCommand`.
