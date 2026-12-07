# ADR-0003: Storage Abstraction — Azurite (Docker/Cloud) and Local File System (Desktop)

- **Status:** `Accepted`
- **Date:** `2026-12-01` (Migrated to SDD ADR on `2026-12-07`)
- **Related Specs / Changes:** `specs/baseline/05-storage-seeding-and-desktop.md`

---

## Context

Profitics archives raw KSeF XML files (`raw-invoices`), GoPOS CSV reports (`raw-sales-reports`), PKCS#12 KSeF certificates (`ksef-certificates`), and manual expense attachments (`manual-attachments`). Storing large blobs in SQL Server inflates DB files, while running Azurite as a mandatory external daemon creates friction for the standalone `Profitics.Desktop` Photino application.

---

## Decision

Define `IBlobStorageService` in `Profitics.Application` with two interchangeable adapters selected by `Storage:Provider` (`KsefStorageModuleExtensions.cs`):
1. `AzuriteBlobStorageService` (default for Docker / cloud Azure Blob Storage).
2. `LocalFileSystemBlobStorageService` (default for `Profitics.Desktop`, enforcing canonical `Path.GetFullPath` containment).

---

## Alternatives Considered

1. **SQL Server `VARBINARY(MAX)`:** Rejected due to buffer pool pressure and backup bloat.
2. **Azurite-only:** Rejected because `Profitics.Desktop` must run without Docker or external Azurite processes.

---

## Consequences

### Positive
- Zero code changes between local desktop storage, Docker Azurite, and Azure Blob Storage.
- Keeps MS SQL Server lean and focused on relational + analytical workloads.

### Negative / Trade-offs
- Minor behavioral differences between `LocalFileSystemBlobStorageService` and `AzuriteBlobStorageService` (zero-byte check, returned path vs URI) require careful handling by callers and future alignment.
