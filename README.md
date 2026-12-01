# Profitics

**Production-grade .NET 8 (LTS) Cost Control, Polish KSeF XML e-Invoice Ingestion & GoPOS Margin Analytics Platform for HoReCa**

Profitics is a Clean Architecture / Modular Monolith application built in C# 12 on .NET 8. It automates hospitality cost control by ingesting Polish **KSeF (`FA(2)` / `FA(3)`) XML** purchase invoices, enforcing payment discipline, archiving raw documents in **Azure Blob Storage (Azurite)**, and correlating categorized costs with **GoPOS 10-column CSV** sales exports via **Dapper + T-SQL** window analytics (`LAG()`, `SUM() OVER ()`).

---

## Key Capabilities

- **KSeF XML Ingestion (`FA(2)` & `FA(3)`) + KSeF API 2.0 Client:**
  - Namespace-resilient `LocalName` XML parser hardened against XXE (`DtdProcessing.Prohibit`, `XmlResolver = null`), with 4-tier payment due-date resolution and automatic line-item price/VAT fallback calculations.
  - KSeF API 2.0 integration (`POST /auth/challenge` → RSA-SHA256 **XAdES** signature → JWT `accessToken` / `refreshToken`, incremental purchase invoice sync with `SubjectType = "Subject2"`, `DateType = "Invoicing"`, a **5-minute overlap buffer**, and `Microsoft.Extensions.Http.Resilience` / Polly retry + circuit breaker), plus zero-certificate `Local` mode for manual XML upload and demo evaluation.
  - **Idempotency & Immutable Archival:** Content deduplication by XML SHA-256 hash and filtered unique SQL index on `KsefNumber` (`WHERE KsefNumber IS NOT NULL`); raw XML and CSV payloads stored in Azurite (`raw-invoices`, `raw-sales-reports`).
- **Strategy-Based Cost Categorization & Payment Tracking:**
  - Priority chain: `SupplierNip` rule → weighted `NetAmount` `ProductKeyword` matching across `FaWiersz` lines → fallback `Do przypisania` (`UNASSIGNED`), preserving `ManualOverride` choices.
  - Payment lifecycle (`Unpaid`, `PartiallyPaid`, `Paid`, `Overdue`), 1-click full payment, partial installments, 7/14-day liability forecasts, and Hangfire nightly overdue sweeps (`OverdueInvoicesJob`) using `.NET 8 TimeProvider`.
- **Real-World 10-Column GoPOS CSV Importer & Dapper T-SQL Analytics:**
  - Handles Polish GoPOS product exports (`Data utworzenia,Numer rachunku,Produkt,"Ilość sprzedanych","Wartość sprzedaży","Wartość sprzedaży netto","Wartość zniżek","Wartość bez zniżek","Zysk","Koszt"`) with single-digit day dates (`d.MM.yyyy`, e.g. `"3.09.2026"`), `decimal(10,3)` fractional quantities (`"0,5"`), quoted comma decimals, negative profit on 100% discounts (`"-12,22"`), strict UTF-8 → `Windows-1250` fallback, and product normalization (`"Karafka wody."` → `"Karafka wody"`).
  - Upserts by natural key `(SaleDate, ReceiptNumber, NormalizedProductName)` to prevent double-counting overlapping exports.
  - **Food Cost % & Beverage Cost %:** Strictly excludes tips (`Napiwek` → `Excluded`) and takeaway boxes (`Opakowanie na wynos` → `Packaging`) from denominators, compares actual KSeF Kitchen+Bar net costs against POS `TheoreticalCost`, and reports `TotalDiscountAmount`.
  - **Supplier Price Drift Alerts (`>5%`):** T-SQL `LAG() OVER (PARTITION BY SupplierNip, NormalizedProductName, UnitOfMeasure ORDER BY IssueDate, ImportedAtUtc, LineNumber)` computed in a CTE *prior* to date-range filtering so cross-month price jumps are never missed.
- **Polish Razor MVC Dashboard + Swagger REST API v1 + Demo Seeder:**
  - Bootstrap 5 + Chart.js dashboard defaulting to a **rolling 30-day window** (with monthly & 90-day presets), interactive cost breakdown & margin trend charts, 7/14-day liabilities, price alerts, rule management, and Hangfire `/hangfire` monitoring.
  - `DemoDataSeeder` (enabled via `DemoMode:Enabled=true`) generates 3 months of valid synthetic `FA(2)`/`FA(3)` XML invoices (using synthetic `999*` modulo-11 NIPs with intentional `>5%` price hikes) and a 90-day 10-column GoPOS CSV.

---

## Architecture

```mermaid
flowchart TB
    UI["Polish Razor MVC Dashboard (Bootstrap 5 + Chart.js)"] --> App["Profitics.Application (CQRS-lite & Strategies)"]
    API["REST API v1 (/api/v1/* + Swagger)"] --> App
    Jobs["Hangfire Jobs (KsefSyncJob / OverdueInvoicesJob)"] --> App

    App --> Domain["Profitics.Domain (Aggregates, Value Objects, Result&lt;T&gt;)"]
    App -->|"Write Commands & Migrations"| EF["EF Core 8 (AppDbContext)"]
    App -->|"Analytical Queries & LAG()"| Dapper["Dapper + Raw T-SQL"]
    App -->|"Raw XML / CSV Blobs"| Azurite["Azure Blob Storage / Azurite"]
    App -->|"XAdES + JWT + Polly"| KSeF["KSeF API 2.0 / Local Adapter"]

    EF --> SQL[("MS SQL Server 2022")]
    Dapper --> SQL
    Jobs --> SQL
```

### Key Architectural Decisions
- **Hybrid Persistence (EF Core 8 + Dapper):** EF Core enforces aggregate invariants, migrations, and optimistic consistency on writes; Dapper executes parameterized T-SQL window functions (`LAG()`, `SUM() OVER ()`, `NULLIF`) with zero LINQ translation overhead on analytical reads.
- **Explicit Functional `Result<T>` & `.NET 8 TimeProvider`:** Business rejections (invalid NIP checksum, XXE attempt, duplicate XML hash, overpayment) return typed `Error` values mapped cleanly to RFC 7807 `ProblemDetails`; all date-sensitive logic is decoupled via `TimeProvider`.
- **OSS License Hygiene:** Lightweight explicit `ICommandHandler<,>` / `IQueryHandler<,>` contracts avoid commercial mediator lock-in, and `FluentAssertions` is pinned at `6.12.2` (Apache-2.0).

---

## Quickstart with Docker Compose

1. Copy the environment template (optional — sensible dev defaults are wired in `docker-compose.yml`):
   ```bash
   cp .env.example .env
   ```
2. Launch **MS SQL Server 2022**, **Azurite**, and **Profitics.Web**:
   ```bash
   docker compose up --build
   ```
3. Open in your browser (Demo Mode automatically migrates the database and seeds 3 months of synthetic invoices & GoPOS sales on first boot):
   - **Dashboard (PL):** `http://localhost:8080/`
   - **Swagger / OpenAPI:** `http://localhost:8080/swagger`
   - **Hangfire Dashboard:** `http://localhost:8080/hangfire`
   - **Health Check:** `http://localhost:8080/health`

---

## Testing Strategy (Dual-School Verification)

| Layer | Project | Approach | Tools |
| :--- | :--- | :--- | :--- |
| **Unit Tests** | `tests/Profitics.UnitTests` | **London School** (isolated domain, XML/CSV parsing, categorization strategies, handler contracts) | `xUnit`, `FluentAssertions 6.12.2`, `NSubstitute`, `FakeTimeProvider` |
| **Integration Tests** | `tests/Profitics.IntegrationTests` | **Classical / Chicago School** (real EF Core migrations, unique/filtered SQL indexes, Dapper `LAG()`, Food Cost % tip exclusion, `WebApplicationFactory` HTTP E2E, `DemoDataSeeder`) | `xUnit`, `Testcontainers.MsSql` (`mssql/server:2022-latest`), `WebApplicationFactory<Program>` |

### Running Tests Locally
Ensure **Docker Desktop** is running for `Testcontainers.MsSql`, then execute:

```bash
dotnet build Profitics.sln -c Release
dotnet test Profitics.sln -c Release --no-build
```

*(If running on a workstation with only the .NET 9/10 SDK installed alongside .NET 8 targets, set `DOTNET_ROLL_FORWARD=Major` before `dotnet test`.)*

---

## Documentation Index

- [Functional & Domain Specification (`docs/SPEC.md`)](docs/SPEC.md)
- [Technical Architecture, Database Schema & T-SQL (`docs/ARCHITECTURE.md`)](docs/ARCHITECTURE.md)
- [Test Strategy & Verification Matrix (`docs/TEST_PLAN.md`)](docs/TEST_PLAN.md)
- [Multi-Agent Orchestration & Task Breakdown (`docs/TASKS.md`)](docs/TASKS.md)
