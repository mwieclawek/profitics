# Implementation Plan: `002-fix-ksef-sync-stall-and-empty-query`

- **Change ID:** `002-fix-ksef-sync-stall-and-empty-query`
- **Specification:** [`specs/changes/002-fix-ksef-sync-stall-and-empty-query/spec.md`](spec.md)
- **Constitutional Alignment:** Verified against [`specs/CONSTITUTION.md`](../../CONSTITUTION.md) (no EF Core/ASP.NET in `Domain`, `[ValidateAntiForgeryToken]` on MVC POSTs, no secrets in logs, English code/comments, Polish UI)

---

## 1. Architecture Overview

```mermaid
flowchart LR
    UI["_KsefSyncPanel.cshtml<br/>('Sprawdź nowe teraz' + 'Anuluj / Resetuj')"] -->|POST /api/ksef/sync/*| API["KsefSyncApiController"]
    MVC["UploadsController.SyncKsef / CheckNow"] -->|StartKsefIncrementalSyncCommand| COORD
    HF["Hangfire KsefSyncJob"] -->|TryRunScheduledIncrementalAsync| COORD["KsefSyncCoordinator (Singleton)<br/>Watchdog + Active CTS + try/catch/finally"]
    COORD -->|Channel Write| WORKER["KsefSyncBackgroundWorker<br/>Per-item try/catch + Startup Recovery"]
    COORD --> ENGINE
    WORKER --> ENGINE["KsefSyncEngine (Scoped)"]
    ENGINE -->|Concurrent bounded XML fetch| DYN["DynamicKsefClient (Scoped)<br/>SemaphoreSlim-serialized ResolveClientAsync"]
    DYN --> HTTP["KsefHttpClient (QueryDateType, isTruncated, EnsureUtc, Safe Info Logs)"]
```

**No database schema changes or EF Core migrations are required.** `KsefSyncLog.UpdatedAtUtc` and `SyncStatus.Cancelled` (`6`) already exist in the current schema and baseline.

---

## 2. Layer-by-Layer Design

### 2.1 `Profitics.Domain`
- **[`src/Profitics.Domain/Entities/KsefSyncLog.cs`](../../../src/Profitics.Domain/Entities/KsefSyncLog.cs):**
  - Add `TouchProgress(DateTime utcNow)` to update `UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow)` cleanly during long metadata/XML loops so the stale-run watchdog only triggers on genuine stalls.
  - Add `MarkCancelled(DateTime completedAtUtc, string reason)` setting `Status = SyncStatus.Cancelled`, `CompletedAtUtc`, `UpdatedAtUtc`, clearing `CurrentChunkFromUtc` / `CurrentChunkToUtc`, and appending the reason via `AppendError`.
  - Normalize `CompletedAtUtc` / `UpdatedAtUtc` in `RecordChunkCheckpoint`, `IncrementResumeAttempt`, `CompleteRun`, and `MarkFailed` via `PolishTimeHelper.EnsureUtc(...)`.

### 2.2 `Profitics.Application`
- **[`src/Profitics.Application/Common/Interfaces/IKsefAndStoragePorts.cs`](../../../src/Profitics.Application/Common/Interfaces/IKsefAndStoragePorts.cs):**
  - Add `Task<Result<KsefSyncStatusDto>> CancelActiveRunAsync(CancellationToken cancellationToken = default);` to `IKsefSyncCoordinator`.
- **[`src/Profitics.Application/Common/Requests/InvoiceImportRequests.cs`](../../../src/Profitics.Application/Common/Requests/InvoiceImportRequests.cs):**
  - Add `public sealed record CancelKsefSyncCommand : IRequest<Result<KsefSyncStatusDto>>;` and handler `CancelKsefSyncCommandHandler` in `src/Profitics.Application/Invoices/Import/`.
- **[`src/Profitics.Application/Common/Interfaces/IPersistencePorts.cs`](../../../src/Profitics.Application/Common/Interfaces/IPersistencePorts.cs):**
  - Extend `IKsefSyncLogRepository` with `Task<IReadOnlyList<KsefSyncLog>> GetActiveRunsAsync(CancellationToken cancellationToken = default);` (returns `Queued`/`Running` rows ordered newest-first) if needed by watchdog cleanup to guarantee all orphaned active rows—not just the first—are healed.

### 2.3 `Profitics.Infrastructure`
- **[`src/Profitics.Infrastructure/Ksef/KsefOptions.cs`](../../../src/Profitics.Infrastructure/Ksef/KsefOptions.cs):**
  - Add `public string QueryDateType { get; set; } = "PermanentStorage";` (validated to `"PermanentStorage"` or `"Invoicing"`, defaulting safely to `"PermanentStorage"`).
  - Add `public int StaleRunTimeoutMinutes { get; set; } = 10;` (clamped `>= 2`).
- **[`src/Profitics.Infrastructure/Ksef/DynamicKsefClient.cs`](../../../src/Profitics.Infrastructure/Ksef/DynamicKsefClient.cs):**
  - Fix Root Cause #1: add `private readonly SemaphoreSlim _resolveLock = new(1, 1);` and cache the resolved `(IKsefClient Client, string ClientName)` within the DI scope so concurrent `Task.WhenAll` calls inside `DownloadMissingXmlsBoundedAsync` never hit scoped `AppDbContext` concurrently.
  - Emit structured `Information` log once per scope resolution stating which client was selected (`KsefHttpClient` vs `LocalKsefClient`), environment, and auth method (never token/certificate material).
- **[`src/Profitics.Infrastructure/Ksef/KsefSyncEngine.cs`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncEngine.cs):**
  - Call `KsefSyncLog.TouchProgress(...)` / persist periodic heartbeat when a window processes batches so legitimate multi-minute chunks do not exceed `StaleRunTimeoutMinutes`.
  - Wrap `ExecuteRunAsync` cleanly so partial XML failures remain isolated (`FailedCount++`) while fatal exceptions still propagate to the caller after preserving already committed chunk checkpoints (or let coordinator `MarkRunFailedSafelyAsync` transition state to `Failed`).
- **[`src/Profitics.Infrastructure/Ksef/KsefSyncCoordinator.cs`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncCoordinator.cs):**
  - **Fix `TryRunScheduledIncrementalAsync` (`catch` missing):** Wrap `engine.ExecuteRunAsync(...)` in `try { ... } catch (OperationCanceledException ex) { ... } catch (Exception ex) { await MarkRunFailedSafelyAsync(log.Id, ...); } finally { UnregisterActiveCts(log.Id); ClearLiveSnapshot(); }`.
  - **Fix `ExecuteQueuedItemAsync`:** Ensure `OperationCanceledException` marks the run `Cancelled` (if cancelled via `CancelActiveRunAsync`) or `Failed` (if host shutdown/unexpected cancellation), rather than silently dropping out.
  - **Watchdog (`CleanupStaleRunsAsync`):** Before checking active runs in `GetStatusAsync`, `EnqueueBackfillAsync`, `EnqueueIncrementalAsync`, and `TryRunScheduledIncrementalAsync`, check all DB `Queued`/`Running` rows: if the run ID is NOT currently tracked in `_activeRunTokens` AND `_timeProvider.GetUtcNow().UtcDateTime - log.UpdatedAtUtc > TimeSpan.FromMinutes(staleMinutes)` (plus an in-memory running task heartbeat check), transition the row via `MarkFailed` with Polish/English diagnostic text and save.
  - **Active Run Cancellation (`CancelActiveRunAsync`):** Acquire short state lock, cancel active in-memory `CancellationTokenSource` if running, drain/mark all `Queued`/`Running` DB rows as `SyncStatus.Cancelled` (`"Synchronizacja anulowana przez użytkownika."`), clear live snapshot, and return updated `KsefSyncStatusDto`.
- **[`src/Profitics.Infrastructure/Ksef/KsefSyncBackgroundWorker.cs`](../../../src/Profitics.Infrastructure/Ksef/KsefSyncBackgroundWorker.cs):**
  - Wrap `_coordinator.ExecuteQueuedItemAsync(item, stoppingToken)` inside `await foreach` with a `try / catch (Exception ex) when (ex is not OperationCanceledException)` safety net + call `MarkRunFailedSafelyAsync` so no single failed run can ever kill the worker channel loop.
  - Ensure `RecoverUnfinishedRunsAsync` inspects ALL startup `Queued`/`Running` rows (already marks `Incremental` as `Failed`; verify and explicitly log counts of recovered `Queued` vs `Running` rows).
- **[`src/Profitics.Infrastructure/Ksef/KsefHttpClient.cs`](../../../src/Profitics.Infrastructure/Ksef/KsefHttpClient.cs):**
  - Read `QueryDateType` from `IOptions<KsefOptions>` (`"PermanentStorage"` default, or `"Invoicing"`).
  - Read `isTruncated` boolean alongside `hasMore` in `QueryInvoiceMetadataAsync` metadata page parsing; if `isTruncated == true`, log a clear warning and fail explicitly or split sub-windows cleanly so the cursor never advances past truncated data silently.
  - Replace `parsedTs.ToUniversalTime()` at line 296 with `PolishTimeHelper.EnsureUtc(parsedTs)`.
  - Add structured `ILogger` `Information` telemetry in `QueryInvoiceMetadataAsync` (URL path + base URL, `dateType`, `sinceUtc..untilUtc`, HTTP status code, returned page count & total metadata count) without logging `Authorization` headers or tokens.

### 2.4 `Profitics.Web` (API & MVC UI)
- **[`src/Profitics.Web/Api/KsefSyncApiController.cs`](../../../src/Profitics.Web/Api/KsefSyncApiController.cs):**
  - Add `[HttpPost("cancel")]` returning `200 OK` (`KsefSyncStatusDto`) via `ICommandHandler<CancelKsefSyncCommand, KsefSyncStatusDto>`.
- **[`src/Profitics.Web/Controllers/UploadsController.cs`](../../../src/Profitics.Web/Controllers/UploadsController.cs) & [`SettingsController.cs`](../../../src/Profitics.Web/Controllers/SettingsController.cs):**
  - Route `UploadsController.SyncKsef` through `ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto>` (identical to `CheckNow`) so even direct POSTs to `/Uploads/SyncKsef` use the coordinator instead of legacy `SyncKsefInvoicesCommandHandler`.
  - Add `[HttpPost]` `[ValidateAntiForgeryToken]` `CancelSync` action on `UploadsController` and `SettingsController` for non-JS progressive enhancement fallback.
- **[`src/Profitics.Web/Views/Uploads/Index.cshtml`](../../../src/Profitics.Web/Views/Uploads/Index.cshtml):**
  - Remove the redundant top-right `Synchronizuj z KSeF` `<form asp-action="SyncKsef">` button (leaving one unambiguous **„Sprawdź nowe teraz”** trigger in `_KsefSyncPanel.cshtml`, or per User Decision #3).
- **[`src/Profitics.Web/Views/Shared/_KsefSyncPanel.cshtml`](../../../src/Profitics.Web/Views/Shared/_KsefSyncPanel.cshtml):**
  - Add visible **„Anuluj / Resetuj”** button inside `#ksefSyncProgressCard` (and JS handler calling `POST /api/ksef/sync/cancel` + refreshing status/logs immediately).

---

## 3. Security, Concurrency & Resilience

- **No Secrets in Logs:** `KsefHttpClient` and `DynamicKsefClient` log only base URL/path, environment (`Production`/`Test`), auth mode (`Token`/`XadesCertificate`), date window, HTTP status, and counts—never KSeF tokens, JWTs, or PFX passwords.
- **Anti-Forgery & Auth:** All MVC POST actions (`StartBackfill`, `CheckNow`, `CancelSync`, `SyncKsef`) retain `[ValidateAntiForgeryToken]` and global authorization policy.
- **Single-Flight + Lock Ordering:** `_resolveLock` in scoped `DynamicKsefClient` is completely independent of singleton `_singleFlightLock` in `KsefSyncCoordinator` (strict hierarchy: Coordinator -> Engine -> DynamicKsefClient -> HttpClient), preventing deadlocks.
- **Zero Migrations:** Reuses existing `UpdatedAtUtc`, `SyncStatus.Cancelled`, `ErrorMessage`, and `CurrentChunk*` columns.

---

## 4. Risks & Mitigations

| Risk | Mitigation |
| :--- | :--- |
| Long legitimate backfill chunk (> 10 min) falsely flagged stale | Update `UpdatedAtUtc` heartbeat in DB when paging metadata and between XML download batches; only mark stale when no active in-memory token exists OR heartbeat exceeds `StaleRunTimeoutMinutes`. |
| Changing default `QueryDateType` to `PermanentStorage` changes test expectations | Make `QueryDateType` configurable in `KsefOptions` and verify both `PermanentStorage` and `Invoicing` payloads/responses in unit tests. |
| Cancelling a run while `ExecuteQueuedItemAsync` is mid-save | Cancel per-run linked `CancellationTokenSource`, wait cleanly or guard DB completion against overwriting `SyncStatus.Cancelled`. |
