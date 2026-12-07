# ADR-0002: Hybrid Persistence — EF Core 8 (Writes) + Dapper & Raw T-SQL (Analytics)

- **Status:** `Accepted`
- **Date:** `2026-11-30` (Migrated to SDD ADR on `2026-12-07`)
- **Related Specs / Changes:** `specs/baseline/00-system-overview.md`, `specs/baseline/04-sales-and-analytics.md`

---

## Context

Profitics enforces transactional aggregate invariants and SQL-level uniqueness (`UX_Invoices_XmlSha256Hash`, `UX_Invoices_KsefNumber`, `UX_SalesRecords_SaleDate_Receipt_Product`), while HoReCa analytics require SQL Server window functions (`LAG()`, `SUM() OVER ()`, `NULLIF`), `FULL OUTER JOIN` monthly series, and cross-month historical price partitions prior to date filtering.

---

## Decision

1. Use **EF Core 8** (`AppDbContext`, Fluent `IEntityTypeConfiguration<T>`, Code-First Migrations, `IUnitOfWork`) exclusively for writes, CRUD operations, and schema management.
2. Use **Dapper** + hand-crafted parameterized T-SQL inside `AnalyticsReadRepository` (`DapperSqlConnectionFactory`, `SqlDateOnlyTypeHandler`) for read-only analytical queries.

---

## Alternatives Considered

1. **EF Core LINQ for all analytics:** Rejected because `LAG()` windowing prior to date predicates (`GetPriceDriftAlertsAsync`) and `FULL OUTER JOIN` trends are awkward or unsupported cleanly in EF LINQ.
2. **Dapper everywhere:** Rejected to preserve EF Core migration tooling, aggregate encapsulation, and change-tracked command consistency.

---

## Consequences

### Positive
- Optimal T-SQL execution plans for window analytics with minimal object allocation.
- Clean schema evolution and aggregate consistency via EF Core migrations.

### Negative / Trade-offs
- Raw T-SQL queries in `AnalyticsReadRepository` are verified primarily by `Testcontainers.MsSql` integration tests rather than compile-time LINQ checks.
