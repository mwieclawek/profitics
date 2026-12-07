# Profitics

**Production-grade .NET 8 (LTS) Cost Control, Polish KSeF XML e-Invoice Ingestion & GoPOS Margin Analytics Platform for HoReCa**

Profitics is a Clean Architecture / Modular Monolith application built in C# 12 on .NET 8. It automates hospitality cost control by ingesting Polish **KSeF (`FA(2)` / `FA(3)`) XML** purchase invoices and non-KSeF manual expenses, enforcing payment discipline, archiving raw documents in **Azure Blob Storage (Azurite)** or **Local File System**, and correlating categorized costs with **GoPOS 10-column CSV** sales exports via **Dapper + T-SQL** window analytics (`LAG()`, `SUM() OVER ()`).

---

## Key Capabilities

- **Clean Startup, Cookie Authentication & Forced First-Login Password Change:**
  - Clean database startup by default (`DemoMode:Enabled=false`): `SystemBaselineSeeder` seeds only the 7 system cost categories and the default administrator account (`admin@profitics.local`) when `dbo.AppUsers` is empty—zero sample invoices, sales, or synthetic rules.
  - Cookie authentication (`HttpOnly`, `SameSite=Lax`, 8h sliding expiration) with global `FallbackPolicy = RequireAuthenticatedUser()` across MVC views, REST APIs (`401` JSON `ProblemDetails` for `/api/*`), Swagger UI, and Hangfire `/hangfire`. Only `/Account/Login`, `/health`, and static login/PWA assets are public.
  - `MustChangePasswordMiddleware` redirects authenticated users with `MustChangePassword = true` to `/Account/ChangePassword` (and returns `403 Forbidden` `ProblemDetails` on `/api/*`) until the initial password is changed.
- **KSeF Configuration Panel (`/Settings/Ksef`) & Encrypted Secret Protection:**
  - Configure company NIP, KSeF 2.0 environment (`Test`, `Demo`, `Production`), auth mode (`Token` or PKCS#12 `.p12`/`.pfx` `XadesCertificate`), and background auto-sync interval via `/Settings/Ksef` or `/api/settings/ksef`.
  - Tokens and certificate passwords are encrypted at rest via `ISecretProtector` backed by ASP.NET Core `IDataProtectionProvider` (`PersistKeysToFileSystem` configured via `DataProtection:KeyRingPath`). Plaintext secrets are never logged or returned—APIs/UI expose only `HasToken`, `MaskedToken` (e.g., `****-a1b2`), and `HasCertificate`.
  - Live connection test (**Testuj połączenie** / `POST /api/settings/ksef/test`) updates connection status; `/Uploads` blocks manual KSeF sync with a warning banner linking to `/Settings/Ksef` while `NotConfigured`.
- **KSeF XML Ingestion (`FA(2)` & `FA(3)`) + KSeF API 2.0 Client:**
  - Namespace-resilient `LocalName` XML parser hardened against XXE (`DtdProcessing.Prohibit`, `XmlResolver = null`), with 4-tier payment due-date resolution and automatic line-item price/VAT fallback calculations.
  - KSeF API 2.0 integration (`POST /auth/challenge` → RSA-SHA256 **XAdES** signature → JWT `accessToken` / `refreshToken`, incremental purchase invoice sync with `SubjectType = "Subject2"`, `DateType = "Invoicing"`, a **5-minute overlap buffer**, and `Microsoft.Extensions.Http.Resilience` / Polly retry + circuit breaker), plus zero-certificate `Local` mode for manual XML upload and demo evaluation.
  - **Idempotency & Immutable Archival:** Content deduplication by XML SHA-256 hash (`WHERE XmlSha256Hash IS NOT NULL`) and filtered unique SQL index on `KsefNumber` (`WHERE KsefNumber IS NOT NULL`); raw XML, CSV, certificates, and manual attachments stored in Azurite or `LocalFileSystemBlobStorageService`.
- **Manual Expenses, Payment Methods, CSV/PDF Exports & PWA:**
  - **Manual Costs (`/Invoices/CreateManual` & `POST /api/v1/invoices/manual`):** Record non-KSeF expenses (ZUS, rent, foreign invoices, NIP receipts) with optional `.pdf`/`.jpg`/`.png` attachments (`manual-attachments`).
  - **Payment Method Tracking:** Capture `BankTransfer`, `Cash`, `Card`, or `Other` during 1-click full payment, partial installments, and manual expense creation.
  - **CSV & QuestPDF Exports:** Export filtered invoices to UTF-8 BOM `;`-delimited CSV (`/Invoices/ExportCsv` & `/api/v1/invoices/export-csv`) and preview/download A4 Polish invoice summaries via QuestPDF (`/Invoices/{id}/Pdf` & `/api/v1/invoices/{id}/pdf`).
  - **Progressive Web App (PWA):** Includes `/manifest.json`, `/sw.js`, and `/icons/icon.svg` for desktop browser installation.
- **Strategy-Based Cost Categorization & GoPOS CSV Margin Analytics:**
  - Priority chain: `SupplierNip` rule → weighted `NetAmount` `ProductKeyword` matching across `FaWiersz` lines → fallback `Do przypisania` (`UNASSIGNED`), preserving `ManualOverride` choices.
  - Handles real-world 10-column GoPOS CSV exports (`d.MM.yyyy`, `decimal(10,3)`, UTF-8 → `Windows-1250`), upserting by `(SaleDate, ReceiptNumber, NormalizedProductName)` and strictly excluding tips (`Napiwek`) and packaging from **Food Cost %** / **Beverage Cost %** denominators.
  - **Supplier Price Drift Alerts (`>5%`):** T-SQL `LAG()` window analytics across historical supplier invoice lines prior to date filtering.
- **Desktop Host (`src/Profitics.Desktop`):**
  - Cross-platform **Photino.NET** native WebView shell booting `Profitics.Web` in-process on `http://127.0.0.1:0` with `Storage:Provider = "LocalFileSystem"` (zero Azurite dependency).

---

## Architecture

```mermaid
flowchart TB
    Desktop["Profitics.Desktop (Photino.NET)"] -->|"In-Process Kestrel"| Web
    Browser["Browser / PWA (Polish Razor MVC + Bootstrap 5)"] --> Web["Profitics.Web (Cookie Auth + MustChangePassword)"]
    API["REST API v1 (/api/v1/* & /api/settings/ksef)"] --> App
    Web --> App["Profitics.Application (CQRS-lite & Strategies)"]
    Jobs["Hangfire Jobs (KsefSyncJob / OverdueInvoicesJob)"] --> App

    App --> Domain["Profitics.Domain (Aggregates, Value Objects, Result&lt;T&gt;)"]
    App -->|"Write Commands & Migrations"| EF["EF Core 8 (AppDbContext)"]
    App -->|"Analytical Queries & LAG()"| Dapper["Dapper + Raw T-SQL"]
    App -->|"Blobs (Azurite or LocalFileSystem)"| Storage["IBlobStorageService"]
    App -->|"XAdES / Token + Polly"| KSeF["KSeF API 2.0 / Local Adapter"]

    EF --> SQL[("MS SQL Server 2022")]
    Dapper --> SQL
    Jobs --> SQL
```

### Key Architectural Decisions
- **Hybrid Persistence (EF Core 8 + Dapper):** EF Core enforces aggregate invariants, migrations, and optimistic consistency on writes; Dapper executes parameterized T-SQL window functions (`LAG()`, `SUM() OVER ()`, `NULLIF`) with zero LINQ translation overhead on analytical reads.
- **Explicit Functional `Result<T>` & `.NET 8 TimeProvider`:** Business rejections (invalid NIP checksum, XXE attempt, duplicate XML hash, overpayment) return typed `Error` values mapped cleanly to RFC 7807 `ProblemDetails`; all date-sensitive logic is decoupled via `TimeProvider`.
- **OSS License Hygiene:** Lightweight explicit `ICommandHandler<,>` / `IQueryHandler<,>` contracts avoid commercial mediator lock-in, `FluentAssertions` is pinned at `6.12.2` (Apache-2.0), and QuestPDF uses the Community License.

---

## Quickstart

### 1. Docker Compose (Clean Production-Like Default)
By default (`DemoMode:Enabled=false`), Profitics starts with a clean database containing only the 7 base cost categories and the default administrator account.

1. Copy the environment template (optional — sensible dev defaults are wired in `docker-compose.yml`):
   ```bash
   cp .env.example .env
   ```
2. Launch **MS SQL Server 2022**, **Azurite**, and **Profitics.Web**:
   ```bash
   docker compose up --build
   ```
3. Sign in at `http://localhost:8080/Account/Login`:
   - **Email:** `admin@profitics.local`
   - **Initial Password:** value of `AUTH_DEFAULT_ADMIN_PASSWORD` (dev fallback: `Admin123!`)
   - On first login, Profitics forces an immediate password change at `/Account/ChangePassword`.
4. Available endpoints (authenticated):
   - **Dashboard (PL):** `http://localhost:8080/`
   - **KSeF Configuration:** `http://localhost:8080/Settings/Ksef`
   - **Swagger / OpenAPI:** `http://localhost:8080/swagger`
   - **Hangfire Dashboard:** `http://localhost:8080/hangfire`
   - **Health Check (anonymous):** `http://localhost:8080/health`

### 2. Docker Compose Demo Mode (3-Month Synthetic Dataset)
To evaluate Profitics pre-populated with 3 months of synthetic `FA(2)`/`FA(3)` invoices, `>5%` price hikes, and 90-day GoPOS CSV sales:

```bash
docker compose -f docker-compose.yml -f docker-compose.demo.yml up --build
```

### 3. Desktop Application Mode (`Profitics.Desktop`)
Run Profitics as a native desktop window (Photino.NET) using local file-system blob storage (`Storage:Provider=LocalFileSystem`) and an in-process Kestrel server bound to `http://127.0.0.1:0` (requires MS SQL Server configured via `ConnectionStrings:DefaultConnection`):

```bash
dotnet run --project src/Profitics.Desktop
```

---

## Testing Strategy (Dual-School Verification)

| Layer | Project | Approach | Tools |
| :--- | :--- | :--- | :--- |
| **Unit Tests** | `tests/Profitics.UnitTests` | **London School** (isolated domain, XML/CSV parsing, categorization strategies, auth/secret/KSeF settings handlers) | `xUnit`, `FluentAssertions 6.12.2`, `NSubstitute`, `FakeTimeProvider` |
| **Integration Tests** | `tests/Profitics.IntegrationTests` | **Classical / Chicago School** (real EF Core migrations, unique/filtered SQL indexes, Dapper `LAG()`, Food Cost % tip exclusion, `WebApplicationFactory` HTTP E2E, `DemoDataSeeder`) | `xUnit`, `Testcontainers.MsSql` (`mssql/server:2022-latest`), `WebApplicationFactory<Program>` |

### Running Tests Locally
Ensure **Docker Desktop** is running for `Testcontainers.MsSql`, then execute:

```bash
dotnet build Profitics.sln -c Release
dotnet test Profitics.sln -c Release --no-build
```

*(If running on a workstation with only the .NET 9/10 SDK installed alongside .NET 8 targets, set `DOTNET_ROLL_FORWARD=Major` before `dotnet test`.)*

---

## Specification-Driven Development (SDD)

Profitics is governed by **Specification-Driven Development (SDD)** (`No Spec, No Code`). All changes to `src/` or `tests/` follow a strict 6-stage lifecycle (`Specify -> Plan -> Break down -> [HUMAN APPROVAL GATE] -> Implement in Waves -> Verify & Sync Baseline`) with 1:1 requirement traceability (`REQ-*` -> `tasks.md` -> xUnit `[Trait("Requirement", "REQ-...")]` -> `verification.md`).

- **Agent Rules & Workflows:** [`AGENTS.md`](AGENTS.md), [`.agent/rules/sdd-governance.md`](.agent/rules/sdd-governance.md), [`.agent/workflows/sdd-feature.md`](.agent/workflows/sdd-feature.md), [`.agent/workflows/sdd-bugfix.md`](.agent/workflows/sdd-bugfix.md)
- **Engineering Constitution:** [`specs/CONSTITUTION.md`](specs/CONSTITUTION.md)
- **Code-Synchronized Baseline Specs:** [`specs/baseline/`](specs/baseline/00-system-overview.md) (`00`–`05`)
- **Architectural Decision Records:** [`specs/adr/`](specs/adr/0001-clean-architecture-and-cqrs-lite.md)
- **Change Packages:** [`specs/changes/`](specs/changes/001-ksef-backfill-and-polling/spec.md)

*(Legacy `docs/*.md` files now serve strictly as redirect pointers to `specs/`.)*
