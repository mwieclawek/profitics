# Profitics — Multi-Agent Orchestration & Task Breakdown

**Version:** 1.0 (SDD Gate — Phase 1)  
**Purpose:** Deterministic, zero-collision work decomposition across Phases 2, 3, and 4.  

---

## 1. Orchestration Protocol & Quality Gates

1. **Phase 1 (Specification — Current Gate):** Complete `docs/SPEC.md`, `docs/ARCHITECTURE.md`, `docs/TEST_PLAN.md`, `docs/TASKS.md`. **STOP and await explicit user approval (`"OK / zatwierdzam"`).**
2. **Phase 2 (Foundation — Sequential Orchestrator Pass):** Create `Profitics.sln`, all 6 `.csproj` files, shared Domain entities/Value Objects/`Result<T>`, shared Application ports & DTO contracts, `AppDbContext` + EF Core Initial Migration, Docker files, and minimal `Program.cs`. Verify `dotnet build` succeeds with **0 errors and 0 warnings in Domain/Application**.
3. **Phase 3 (Parallel Worker Delegation — 4 Concurrent Streams):** Launch Workers A, B, C, and D concurrently using the strict file ownership boundaries in Section 3. No worker may modify Domain, `AppDbContext`, `Program.cs`, or another worker's assigned directories.
4. **Phase 4 (Integration, Testcontainers & Final Documentation):** Wire module DI extensions and Hangfire recurring jobs in `Program.cs`, implement and run `Profitics.IntegrationTests` with `Testcontainers.MsSql`, verify `dotnet build` & `dotnet test`, and generate `README.md`.

---

## 2. Phase 2 — Foundation & Shared Contracts Checklist

### 2.1 NuGet Package Matrix (Pinned Versions)
| Project | Packages |
| :--- | :--- |
| `Profitics.Domain` | *(None — pure .NET 8 BCL)* |
| `Profitics.Application` | `FluentValidation` (`11.11.0`), `FluentValidation.DependencyInjectionExtensions` (`11.11.0`), `Microsoft.Extensions.Logging.Abstractions` (`8.0.*`) |
| `Profitics.Infrastructure` | `Microsoft.EntityFrameworkCore.SqlServer` (`8.0.11`), `Microsoft.EntityFrameworkCore.Design` (`8.0.11`), `Dapper` (`2.1.35`), `CsvHelper` (`33.0.1`), `Azure.Storage.Blobs` (`12.22.2`), `Hangfire.Core` (`1.8.17`), `Hangfire.SqlServer` (`1.8.17`), `Hangfire.AspNetCore` (`1.8.17`), `Microsoft.Extensions.Http.Resilience` (`8.10.0`), `System.Text.Encoding.CodePages` (`8.0.0`), `System.Security.Cryptography.Xml` (`8.0.2`) |
| `Profitics.Web` | `Swashbuckle.AspNetCore` (`6.*`), `Microsoft.AspNetCore.Diagnostics.EntityFrameworkCore` (`8.0.*`) |
| `Profitics.UnitTests` | `Microsoft.NET.Test.Sdk` (`17.*`), `xunit` (`2.9.*`), `xunit.runner.visualstudio` (`2.8.*`), `FluentAssertions` (**`6.12.2`**), `NSubstitute` (`5.*`), `Microsoft.Extensions.TimeProvider.Testing` (`8.0.*`) |
| `Profitics.IntegrationTests` | `Microsoft.NET.Test.Sdk` (`17.*`), `xunit` (`2.9.*`), `xunit.runner.visualstudio` (`2.8.*`), `FluentAssertions` (**`6.12.2`**), `Testcontainers.MsSql` (`4.*`), `Microsoft.AspNetCore.Mvc.Testing` (`8.0.*`), `Microsoft.Extensions.TimeProvider.Testing` (`8.0.*`) |

### 2.2 Foundation Artifacts Created in Phase 2
1. Repository hygiene & Docker config: `.gitignore`, `.env.example`, `Dockerfile`, `docker-compose.yml`.
2. `Profitics.sln` and all 6 `.csproj` files (`net8.0`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<RollForward>Major</RollForward>` on tests).
3. `src/Profitics.Domain/**`:
   - `Common/`: `Result.cs`, `Error.cs`, `ErrorType.cs`, `Entity.cs`, `ProductNameNormalizer.cs`.
   - `ValueObjects/`: `Nip.cs`, `Money.cs`, `InvoiceNumber.cs`, `KsefReferenceNumber.cs`.
   - `Enums/`: `PaymentStatus.cs`, `CategorizationSource.cs`, `RuleType.cs`, `SalesCategory.cs`, `SalesRuleMatchType.cs`, `IngestionSource.cs`, `SyncStatus.cs`.
   - `Entities/`: `CostCategory.cs`, `CategorizationRule.cs`, `Invoice.cs`, `InvoiceLine.cs`, `SalesImportBatch.cs`, `SalesRecord.cs`, `SalesProductRule.cs`, `KsefSyncLog.cs`.
4. `src/Profitics.Application/Common/**`:
   - `Messaging/`: `ICommandHandler.cs`, `IQueryHandler.cs`.
   - `Interfaces/`: `IKsefXmlParser.cs`, `IKsefClient.cs`, `IBlobStorageService.cs`, `ICategorizationEngine.cs`, `ICategorizationStrategy.cs`, `ISalesCategoryResolver.cs`, `IGoPosCsvImporter.cs`, `IAnalyticsReadRepository.cs`, `IInvoiceRepository.cs`, `ICategorizationRuleRepository.cs`, `ISalesRepository.cs`, `IKsefSyncLogRepository.cs`, `IUnitOfWork.cs`, `ISqlConnectionFactory.cs`.
   - `Models/` & `Requests/`: Shared cross-module DTOs and Command/Query record contracts so all 4 Phase 3 workers compile against shared types concurrently.
   - `Errors/`: `DomainErrors.cs`.
5. `src/Profitics.Infrastructure/Persistence/**`:
   - `AppDbContext.cs`, `UnitOfWork.cs`, `Configurations/*.cs` (all 8 tables, indexes, system `CostCategories`, and default `SalesProductRules` seed data).
   - `Migrations/*_InitialCreate.cs`.
6. `src/Profitics.Web/Program.cs` (minimal compilable host shell) + `appsettings.json` + `appsettings.Development.json`.

---

## 3. Phase 3 — Parallel Worker Ownership Matrix (Zero File Collisions)

Every Phase 3 worker operates strictly within its assigned paths. Shared contracts (`Domain`, `Application/Common`, `AppDbContext`) are **read-only** during Phase 3.

| Worker | Domain Focus | Exclusive Owned Paths (Write Access) | Shared Read-Only Dependencies |
| :--- | :--- | :--- | :--- |
| **Worker A** | KSeF Ingestion, XML Parser, Blob Storage & Hangfire KSeF Sync | `src/Profitics.Application/Invoices/Import/**`<br>`src/Profitics.Infrastructure/Ksef/**`<br>`src/Profitics.Infrastructure/Storage/**`<br>`src/Profitics.Infrastructure/BackgroundJobs/KsefSyncJob.cs`<br>`src/Profitics.Infrastructure/KsefStorageModuleExtensions.cs`<br>`tests/Profitics.UnitTests/Ksef/**`<br>`tests/Profitics.UnitTests/Storage/**` | `Domain/**`<br>`Application/Common/**`<br>`AppDbContext` (only via `IKsefSyncLogRepository` or dedicated persistence helper in `Ksef/`) |
| **Worker B** | Categorization Engine, Payment Lifecycle, Rules & Invoice Queries | `src/Profitics.Application/Categorization/**`<br>`src/Profitics.Application/Payments/**`<br>`src/Profitics.Application/Invoices/Queries/**`<br>`src/Profitics.Infrastructure/Persistence/Repositories/InvoiceRepository.cs`<br>`src/Profitics.Infrastructure/Persistence/Repositories/CategorizationRuleRepository.cs`<br>`src/Profitics.Infrastructure/BackgroundJobs/OverdueInvoicesJob.cs`<br>`src/Profitics.Infrastructure/CategorizationPaymentsModuleExtensions.cs`<br>`tests/Profitics.UnitTests/Domain/**`<br>`tests/Profitics.UnitTests/Categorization/**`<br>`tests/Profitics.UnitTests/Payments/**` | `Domain/**`<br>`Application/Common/**`<br>`AppDbContext` |
| **Worker C** | GoPOS CSV Importer & Dapper T-SQL Analytics | `src/Profitics.Application/Sales/**`<br>`src/Profitics.Application/Analytics/**`<br>`src/Profitics.Infrastructure/Csv/**`<br>`src/Profitics.Infrastructure/Analytics/**`<br>`src/Profitics.Infrastructure/Persistence/Repositories/SalesRepository.cs`<br>`src/Profitics.Infrastructure/AnalyticsCsvModuleExtensions.cs`<br>`tests/Profitics.UnitTests/Csv/**`<br>`tests/Profitics.UnitTests/Analytics/**` | `Domain/**`<br>`Application/Common/**`<br>`AppDbContext` |
| **Worker D** | Razor MVC Dashboard (PL), REST API Controllers, Swagger & Demo Data Seeder | `src/Profitics.Infrastructure/Seeding/**`<br>`src/Profitics.Web/Controllers/**`<br>`src/Profitics.Web/Api/**`<br>`src/Profitics.Web/Views/**`<br>`src/Profitics.Web/Models/**`<br>`src/Profitics.Web/wwwroot/**`<br>`src/Profitics.Web/WebModuleExtensions.cs`<br>`tests/Profitics.UnitTests/Seeding/**` | `Domain/**`<br>`Application/**` (Command/Query input & output contracts) |

> **Cross-Module Isolation Rule for Phase 3:**
> - Notice how `UploadInvoiceXmlCommand` (Worker A), `MarkInvoiceAsPaidCommand` (Worker B), and `ImportGoPosCsvCommand` (Worker C) live in separate subdirectories and register themselves via separate `Add...Module()` extension files (`KsefStorageModuleExtensions.cs`, `CategorizationPaymentsModuleExtensions.cs`, `AnalyticsCsvModuleExtensions.cs`, `WebModuleExtensions.cs`).
> - Worker D calls `ICommandHandler<,>` and `IQueryHandler<,>` interfaces defined in `Application/Common/` + specific Command/Query records defined by Workers A/B/C (or shared command/query definitions placed in `Application/Contracts/` during Phase 2 so Worker D can compile cleanly in parallel!).
> - **Crucial Optimization:** To enable **true 100% parallel execution** of Worker D alongside Workers A, B, and C without waiting for A/B/C to define their Command/Query record signatures, **Phase 2 will place the public Command/Query record types (`UploadInvoiceXmlCommand`, `MarkInvoiceAsPaidCommand`, `ImportGoPosCsvCommand`, etc.) in `Application/Common/Requests/` (or `Application/Contracts/`)**, leaving the `Handler` and `Validator` implementations in the respective worker directories!

---

## 4. Detailed Worker Task Cards

### Package A — Worker A: `KSeF 2.0 & Blob Storage`
- **`KsefXmlParser`:** Implement `IKsefXmlParser` supporting `FA(2)` and `FA(3)` via `LocalName` matching, hardened `XmlReaderSettings` (`DtdProcessing.Prohibit`, `XmlResolver = null`), `TerminPlatnosci/Termin` / `TerminOpis` / `Zaplacono` / `+14d` fallback, `P_9A` / `P_11` fallback derivation, and `ProductNameNormalizer.Normalize`.
- **`AzuriteBlobStorageService`:** Implement `IBlobStorageService` using `BlobServiceClient`, automatically calling `CreateIfNotExistsAsync` for `raw-invoices` and `raw-sales-reports`, deterministic blob path generation, and stream upload/download.
- **`KsefHttpClient` (API 2.0) & `LocalKsefClient`:** Implement `IKsefClient` following KSeF API 2.0 (`POST /auth/challenge` -> XAdES Type 1 cert signature -> JWT `accessToken`/`refreshToken`, `POST /invoices/query/metadata` with `SubjectType = "Subject2"` and `DateType = "Invoicing"` using a **5-minute overlap buffer**, `GET /invoices/ksef/{ksefNumber}`) protected by `AddStandardResilienceHandler`; `LocalKsefClient` runs cleanly without certificates in Demo/Local mode.
- **`UploadInvoiceXmlCommandHandler`, `UploadInvoiceBatchCommandHandler` & `SyncKsefInvoicesCommandHandler`:** Enforce SHA-256 and `KsefNumber` idempotency, upload XML to Azurite, run `ICategorizationEngine`, persist via `IInvoiceRepository` + `IUnitOfWork`.
- **`KsefSyncJob`:** Hangfire job invoking `SyncKsefInvoicesCommandHandler` and writing `KsefSyncLog`.
- **Unit Tests (`tests/Profitics.UnitTests/Ksef/**`, `Storage/**`):** `UT-KSEF-01`..`UT-KSEF-09` using `NSubstitute`, ephemeral RSA XAdES cert, and stub `HttpMessageHandler`.

### Package B — Worker B: `Categorization Engine & Payments`
- **`CategorizationEngine` & Strategies:** Implement `SupplierNipCategorizationStrategy`, `ProductKeywordCategorizationStrategy` (weighted by `Line.NetAmount`), and `FallbackCategorizationStrategy` (`UNASSIGNED` / `Do przypisania`).
- **Repositories:** Implement `InvoiceRepository` (EF Core with `Include(i => i.Lines)` and duplicate hash/KSeF checks) and `CategorizationRuleRepository`.
- **Payment & Categorization Handlers:**
  - `MarkInvoiceAsPaidCommandHandler`
  - `RecordPartialPaymentCommandHandler`
  - `AssignInvoiceCategoryCommandHandler` (sets `ManualOverride`, optional rule creation)
  - `CreateCategorizationRuleCommandHandler`, `ToggleCategorizationRuleCommandHandler`, `DeleteCategorizationRuleCommandHandler`
  - `GetInvoicesListQueryHandler`, `GetInvoiceDetailQueryHandler`, `GetUpcomingLiabilitiesQueryHandler` (overdue, 7d, 14d buckets), `GetCategorizationRulesQueryHandler`.
- **`OverdueInvoicesJob`:** Hangfire daily sweep transitioning expired `Unpaid`/`PartiallyPaid` invoices to `Overdue` via `TimeProvider`.
- **Unit Tests (`tests/Profitics.UnitTests/Domain/**`, `Categorization/**`, `Payments/**`):** `UT-DOM-01`..`UT-DOM-10`, `UT-CAT-01`..`UT-CAT-05`, `UT-PAY-01`..`UT-PAY-02` with `FakeTimeProvider` and `NSubstitute`.

### Package C — Worker C: `GoPOS CSV Importer & Dapper Analytics`
- **`GoPosCsvImporter`:** Implement `IGoPosCsvImporter` using `CsvHelper` supporting the real 10-column GoPOS export (plus optional `Kategoria` column & custom `GoPosColumnMapping`), UTF-8/Windows-1250 detection, `,`/`;` delimiter sniffing, `["d.MM.yyyy", "dd.MM.yyyy", "yyyy-MM-dd"]` date parsing, `decimal(10,3)` quantities (`"0,5"`), quoted Polish comma decimals & integers (`"26"`, `"-12,22"`), `DiscountAmount`, `TheoreticalCost`, `ProductNameNormalizer.Normalize`, and `(SaleDate, ReceiptNumber, NormalizedProductName)` aggregation.
- **`SalesCategoryResolver`, `SalesRepository` & Sales Rule Handlers:** Resolve optional `Kategoria` column -> `SalesProductRules` (`ExactNormalizedName` -> `KeywordContains`) -> `Unmapped`; check `CsvSha256Hash` idempotency; upload CSV to `raw-sales-reports`; upsert `SalesRecords` by `(SaleDate, ReceiptNumber, NormalizedProductName)` and update existing `Unmapped` rows on new rule creation.
- **Dapper Infrastructure:** Implement `DapperSqlConnectionFactory` and `SqlDateOnlyTypeHandler` (`Dapper.SqlMapper.TypeHandler<DateOnly>`).
- **`AnalyticsReadRepository`:** Implement raw T-SQL Dapper queries (`GetCostSummaryByCategoryAsync`, `GetFoodAndBeverageCostKpisAsync` excluding `Excluded`/`Packaging` from denominators and reporting `TotalDiscountAmount` + `TotalTheoreticalPosCost`, `GetMonthlyCostTrendAsync`, `GetPriceDriftAlertsAsync` with `LAG()` prior to date filter).
- **Application Query Handlers:** `GetCostSummaryQueryHandler`, `GetFoodBeverageCostQueryHandler`, `GetMonthlyCostTrendQueryHandler`, `GetPriceDriftAlertsQueryHandler`.
- **Unit Tests (`tests/Profitics.UnitTests/Csv/**`, `Analytics/**`):** `UT-CSV-01`..`UT-CSV-06` and handler delegation tests with `NSubstitute`.

### Package D — Worker D: `MVC UI, REST API & Demo Data Seeder`
- **`DemoDataSeeder`:** Generates 3 months of valid synthetic KSeF `FA(2)` & `FA(3)` XML documents (with synthetic `999*` mod-11 NIPs, intentional >5% unit price hikes on `"Filet z łososia świeży"`, `"Masło ekstra 82%"`, `"Kawa ziarnista Arabica 1kg"`, `"Piwo rzemieślnicze IPA 30L"`, overdue/7d/14d/paid invoices, and unmapped NIP supplier demonstrating keyword categorization) plus a matching 90-day 10-column GoPOS CSV sales report (including `"3.09.2026"` unpadded dates, `"0,5"` fractional quantities, `"Napiwek"`, `"Opakowanie na wynos"`, `"Karafka wody."`, 100% discounts with negative `"Zysk"`, and `TheoreticalCost`); runs both through the real ingestion handlers + Azurite storage when `DemoMode:Enabled == true`.
- **Polish Razor MVC Views (`Views/**` + `Controllers/**`):**
  - Clean Bootstrap 5 + Chart.js responsive layout (`_Layout.cshtml`) with Polish navigation (`Panel Kontrolny`, `Faktury i Płatności`, `Import XML / CSV`, `Alerty Cenowe`, `Reguły Kategoryzacji`, plus links to `/swagger` and `/hangfire`).
  - Interactive Dashboard defaulting to **rolling 30 days** (`Ostatnie 30 dni`, `Bieżący miesiąc`, `Poprzedni miesiąc`, `90 dni`) with Doughnut cost breakdown, Food/Beverage Cost % trend line, `Suma rabatów` & `Koszt KSeF vs Receptury GoPOS` cards, 7/14d liabilities, and price alerts.
  - Invoices screen with 1-click **"Oznacz jako opłaconą"** form/fetch action, partial payment modal, and inline category selector.
- **REST API Controllers (`Api/**`):**
  - `InvoicesApiController`, `SalesApiController`, `AnalyticsApiController`, `LiabilitiesApiController`, `CategorizationRulesApiController`, `KsefSyncApiController` with OpenAPI XML comments / `[ProducesResponseType]` attributes and a shared `ResultExtensions.ToActionResult()` mapping `ErrorType` to RFC 7807 `ProblemDetails`.
- **Unit Tests (`tests/Profitics.UnitTests/Seeding/**`):** Verify that every generated synthetic KSeF XML parses cleanly through `KsefXmlParser` and generated GoPOS CSV parses cleanly through `GoPosCsvImporter`.

---

## 5. Phase 4 — Final Integration, Testcontainers & Documentation

1. Wire all 4 module extension methods, `FluentValidation`, Swagger, HealthChecks, Hangfire Server/Dashboard + recurring jobs (`ksef-sync-job`, `overdue-invoices-job`), and `DemoDataSeeder` execution inside `src/Profitics.Web/Program.cs`.
2. Build `tests/Profitics.IntegrationTests`:
   - `MsSqlContainerFixture.cs` (`Testcontainers.MsSql`)
   - `ProfiticsWebFactory.cs` (`WebApplicationFactory<Program>`)
   - Integration test suites covering `IT-SQL-01`..`IT-SQL-09` and `IT-API-01`.
3. Execute full solution verification:
   - `dotnet build Profitics.sln --configuration Release`
   - `dotnet test Profitics.sln` (reporting exact unit and integration test results)
   - Verify Docker Compose build/config (`docker compose config` if Docker CLI is installed).
4. Write `README.md` in English containing:
   - Project overview & business value
   - Mermaid Clean Architecture & Data Flow diagram
   - Technology stack & ADRs (EF Core + Dapper `LAG()`, Result Pattern, Azurite, Hangfire, Polly)
   - Testing strategy (London School Unit Tests vs Chicago School Testcontainers Integration Tests)
   - `docker compose up --build` quickstart & local environment variables guide.
