# ADR-0005: Async Channel Queue, Single-Flight Lock & KSeF Acceptance Cursor for Sync

- **Status:** `Accepted` *(Implemented in Change `001-ksef-backfill-and-polling`)*
- **Date:** `2026-12-07`
- **Related Specs / Changes:** `specs/changes/001-ksef-backfill-and-polling/spec.md`, `specs/changes/001-ksef-backfill-and-polling/plan.md`

---

## Context

Synchronizing up to 12+ months of historical KSeF invoices (or running overlapping scheduled and manual incremental polls) inside a synchronous HTTP request creates three severe operational problems:
1. HTTP request timeouts when querying multiple 30-day KSeF windows and downloading hundreds of XML files.
2. Concurrent backfill and Hangfire polling runs racing on the same invoices and cursor state.
3. Missing late-arriving invoices when relying on invoice `IssueDate` (`P_1`) or local `KsefSyncLog.CompletedAtUtc` instead of KSeF's acceptance/invoicing timestamp, plus wasted bandwidth re-downloading XMLs already stored in `dbo.Invoices`.

---

## Decision

1. **In-Process `Channel<KsefSyncWorkItem>` + `BackgroundService` (`KsefSyncBackgroundWorker`):** Manual backfill (`POST /api/ksef/sync/backfill`) and manual incremental checks (`POST /api/ksef/sync/incremental`) enqueue work and return `202 Accepted` immediately with the `SyncLogId`, while `KsefSyncBackgroundWorker` executes windows asynchronously with DB checkpoints per <=30-day chunk and auto-resumes interrupted backfill runs on startup.
2. **Single-Flight Lock (`SemaphoreSlim(1, 1)` + DB Active State):** `KsefSyncCoordinator` enforces strict mutual exclusion across manual backfill, manual incremental check, and Hangfire `KsefSyncJob`, returning `409 Conflict` to conflicting user/API triggers and skipping gracefully on scheduled runs.
3. **Monotonic KSeF Acceptance Cursor & Metadata-First Deduplication:** `KsefConfiguration.LastSyncedKsefTimestampUtc` advances monotonically using the maximum KSeF acceptance/invoicing timestamp from KSeF metadata (only when `FailedCount == 0` in an incremental run), with a 15-minute overlap safety buffer. `KsefSyncEngine` queries metadata pages first, batch-checks `dbo.Invoices` by `KsefReferenceNumber`, and downloads XMLs (max 2 concurrent) strictly for missing invoices.
4. **Rate-Limit Resilience:** `KsefHttpClient` honors `HTTP 429` `Retry-After` headers and uses exponential backoff with jitter on transient errors.

---

## Alternatives Considered

1. **Execute multi-month backfill directly inside Hangfire background jobs:** Rejected because Hangfire's `QueuePollInterval` (15s) adds noticeable UI start latency for interactive "Sprawdź nowe teraz" / backfill UX, and in-memory live progress snapshots (`GET /api/ksef/sync/status`) are cleaner and faster via a singleton coordinator + `Channel<T>`, while Hangfire continues to drive recurring cron scheduling (`KsefSyncJob`) and restart-resilient DB checkpoints handle backfill recovery.
2. **Query KSeF by `IssueDate` (`P_1`):** Rejected because suppliers frequently issue backdated invoices and submit them to KSeF days later; querying by KSeF acceptance (`DateType = "Invoicing"`) guarantees zero missed late submissions.

---

## Consequences

### Positive
- Non-blocking HTTP UX with live 2-second conditional progress polling.
- Zero duplicate XML downloads during routine 15-minute polling.
- Crash-resilient 12-month backfill with per-chunk checkpoints and automatic startup recovery.

### Negative / Trade-offs
- Single-instance `Channel<T>` + `SemaphoreSlim(1, 1)` assumes single-process deployment (appropriate for Profitics' Modular Monolith + Desktop architecture; multi-node scale-out would later require a distributed SQL lease).
