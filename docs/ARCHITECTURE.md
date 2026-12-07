# Profitics — Technical Architecture & Database Design *(Redirect)*

> **DEPRECATED LEGACY ENTRY POINT:** Profitics now uses **Specification-Driven Development (SDD)** as its single source of truth. Architecture, database design, and ADRs have been migrated and synchronized with the actual codebase under `specs/`.

## Where Architecture & ADRs Now Live

- **Engineering Constitution:** [`specs/CONSTITUTION.md`](../specs/CONSTITUTION.md)
- **System Overview, Layer Boundaries & 10-Table Schema:** [`specs/baseline/00-system-overview.md`](../specs/baseline/00-system-overview.md)
- **Module Baselines (`01`–`05`):** [`specs/baseline/`](../specs/baseline/)
- **Architectural Decision Records (`specs/adr/`):**
  - [`0001-clean-architecture-and-cqrs-lite.md`](../specs/adr/0001-clean-architecture-and-cqrs-lite.md)
  - [`0002-hybrid-persistence-ef-core-and-dapper.md`](../specs/adr/0002-hybrid-persistence-ef-core-and-dapper.md)
  - [`0003-storage-abstraction-azurite-and-local-fs.md`](../specs/adr/0003-storage-abstraction-azurite-and-local-fs.md)
  - [`0004-lightweight-cookie-auth-and-dataprotection.md`](../specs/adr/0004-lightweight-cookie-auth-and-dataprotection.md)
  - [`0005-ksef-async-channel-and-incremental-cursor.md`](../specs/adr/0005-ksef-async-channel-and-incremental-cursor.md)
