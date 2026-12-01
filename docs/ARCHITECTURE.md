# Profitics — Technical Architecture & Database Design

**Version:** 1.0 (SDD Gate — Phase 1)  
**Target Stack:** .NET 8 (LTS), ASP.NET Core MVC + Web API, MS SQL Server 2022, EF Core 8, Dapper, Hangfire, Azurite  

---

## 1. Solution Structure & Clean Architecture Layering

The solution (`Profitics.sln`) follows a **Clean Architecture / Modular Monolith** structure with strict inward dependency rules:

```text
Profitics.Web  ───────────────► Profitics.Infrastructure
       │                                      │
       └────────────► Profitics.Application ◄┘
                                │
                                ▼
                      Profitics.Domain
```

### Project Inventory

| Project | Layer | Allowed Dependencies | Compiler Rules |
| :--- | :--- | :--- | :--- |
| `src/Profitics.Domain` | Core Domain | .NET 8 BCL only (zero third-party packages) | `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` |
| `src/Profitics.Application` | Application / CQRS-lite | `Profitics.Domain`, `FluentValidation` | `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` |
| `src/Profitics.Infrastructure` | Infrastructure / Adapters | `Profitics.Application`, EF Core 8, Dapper, Hangfire, Azure.Storage.Blobs, CsvHelper, Http.Resilience | `<Nullable>enable</Nullable>` |
| `src/Profitics.Web` | Presentation (MVC + REST API) | `Profitics.Application`, `Profitics.Infrastructure`, Swashbuckle.AspNetCore | `<Nullable>enable</Nullable>` |
| `tests/Profitics.UnitTests` | Isolated Unit Tests (London) | `Domain`, `Application`, `Infrastructure`, xUnit, FluentAssertions `6.12.2`, NSubstitute | `<Nullable>enable</Nullable>`, `<RollForward>Major</RollForward>` |
| `tests/Profitics.IntegrationTests` | Integration Tests (Chicago) | `Web`, `Infrastructure`, Testcontainers.MsSql, WebApplicationFactory, xUnit, FluentAssertions `6.12.2` | `<Nullable>enable</Nullable>`, `<RollForward>Major</RollForward>` |

### Layer Responsibilities
- **`Profitics.Domain`:**
  - Entities & Aggregates (`Invoice`, `InvoiceLine`, `CostCategory`, `CategorizationRule`, `SalesImportBatch`, `SalesRecord`, `SalesProductRule`, `KsefSyncLog`)
  - Value Objects (`Money`, `Nip`, `InvoiceNumber`, `KsefReferenceNumber`)
  - Enums (`PaymentStatus`, `CategorizationSource`, `RuleType`, `SalesCategory`, `SalesRuleMatchType`, `IngestionSource`, `SyncStatus`)
  - Functional `Result` / `Result<T>` / `Error` types (zero business-logic exceptions)
  - Core domain contracts & pure `TimeProvider`-aware domain behaviors
- **`Profitics.Application`:**
  - Lightweight CQRS-lite interfaces (`ICommandHandler<TCommand, TResult>`, `IQueryHandler<TQuery, TResult>`)
  - Ports / abstractions (`IKsefXmlParser`, `IKsefClient`, `IBlobStorageService`, `ICategorizationEngine`, `IGoPosCsvImporter`, `IAnalyticsReadRepository`, `IInvoiceRepository`, `ICategorizationRuleRepository`, `ISalesRepository`, `IUnitOfWork`, `ISqlConnectionFactory`)
  - Validators (`FluentValidation`), Use Case Command/Query Handlers, Strategy pattern implementations for categorization
- **`Profitics.Infrastructure`:**
  - Write persistence (`AppDbContext`, Fluent entity configurations, EF Core migrations, repositories)
  - Read analytics (`DapperSqlConnectionFactory`, `SqlDateOnlyTypeHandler`, `AnalyticsReadRepository` with raw T-SQL)
  - External integrations (`KsefXmlParser`, `KsefHttpClient` with Polly resilience, `LocalKsefClient`, `AzuriteBlobStorageService`, `GoPosCsvImporter`, Hangfire jobs, `DemoDataSeeder`)
- **`Profitics.Web`:**
  - Polish Razor MVC views (`Dashboard`, `Invoices`, `Upload`, `PriceAlerts`, `Rules`) styled with Bootstrap 5 + Chart.js
  - Versioned REST API (`/api/v1/...`) returning consistent `ProblemDetails` on `Result.Failure`
  - Swagger/OpenAPI UI (`/swagger`), Hangfire Monitoring UI (`/hangfire`), Health Checks (`/health`)

---

## 2. Architectural Diagrams

### 2.1 High-Level Component Architecture

```mermaid
flowchart TB
    User["User (Manager / Accountant)"] -->|"Browser (Polish UI)"| MVC["Profitics.Web (MVC + Chart.js)"]
    ApiClient["External System / Swagger"] -->|"HTTPS JSON / Multipart"| API["Profitics.Web (REST API v1)"]

    MVC --> App["Profitics.Application (CQRS-lite Handlers & Categorization Engine)"]
    API --> App
    HF["Hangfire Background Worker (/hangfire)"] --> App

    App --> Domain["Profitics.Domain (Entities, Value Objects, Result&lt;T&gt;)"]
    App -->|"Write Commands"| EF["EF Core 8 (AppDbContext)"]
    App -->|"Analytical Queries"| Dapper["Dapper + T-SQL (AnalyticsReadRepository)"]
    App -->|"Raw XML / CSV"| Blob["Azurite / Azure Blob Storage"]
    App -->|"Sync e-Invoices"| KSeF["IKsefClient (Polly HttpClient / Local)"]

    EF --> SQL[("MS SQL Server 2022")]
    Dapper -->|"Read-Only / LAG() Window Queries"| SQL
    HF -->|"Hangfire Schema Storage"| SQL
```

### 2.2 KSeF XML Ingestion, Blob Archival & Categorization Flow

```mermaid
sequenceDiagram
    autonumber
    actor Manager
    participant Web as Web / Hangfire
    participant Handler as UploadInvoiceXmlCommandHandler
    participant Repo as IInvoiceRepository (EF Core)
    participant Parser as IKsefXmlParser
    participant Blob as AzuriteBlobStorageService
    participant Engine as ICategorizationEngine
    participant DB as MS SQL Server

    Manager->>Web: Upload KSeF XML file(s)
    Web->>Handler: HandleAsync(UploadInvoiceXmlCommand)
    Handler->>Handler: Compute SHA-256 of raw XML bytes
    Handler->>Repo: ExistsByXmlHashAsync(sha256)
    Repo->>DB: SELECT 1 FROM Invoices WHERE XmlSha256Hash = @hash
    alt Duplicate XML Hash
        DB-->>Repo: Exists (true)
        Handler-->>Web: Result.Failure(Invoice.DuplicateXmlHash)
    else New Document
        Handler->>Parser: Parse(xmlStream, ksefNumber)
        Parser-->>Handler: Result<ParsedInvoiceDto> (Header + FaWiersz lines)
        opt KSeF Number Present
            Handler->>Repo: ExistsByKsefNumberAsync(ksefNumber)
        end
        Handler->>Blob: UploadAsync("raw-invoices", "{yyyy}/{MM}/{sha256}.xml", stream)
        Blob-->>Handler: BlobPath URI
        Handler->>Engine: CategorizeAsync(invoice)
        Engine->>Repo: Load active NIP & Keyword rules
        Engine-->>Handler: CategoryId + CategorizationSource
        Handler->>Repo: AddAsync(invoice) + UnitOfWork.SaveChangesAsync()
        Repo->>DB: INSERT INTO Invoices & InvoiceLines
        Handler-->>Web: Result.Success(ImportInvoiceResult)
    end
```

### 2.3 Database Entity-Relationship Diagram

```mermaid
erDiagram
    CostCategories ||--o{ CategorizationRules : "targets"
    CostCategories ||--o{ Invoices : "classifies"
    Invoices ||--|{ InvoiceLines : "contains"
    SalesImportBatches ||--|{ SalesRecords : "imports"

    CostCategories {
        int Id PK
        nvarchar Code UK
        nvarchar Name
        int SalesGroupCorrelation
        bit IsSystem
        int DisplayOrder
    }

    CategorizationRules {
        uniqueidentifier Id PK
        int RuleType
        nvarchar Pattern
        int TargetCategoryId FK
        int Priority
        bit IsActive
        datetime2 CreatedAtUtc
    }

    Invoices {
        uniqueidentifier Id PK
        nvarchar KsefNumber UK
        char XmlSha256Hash UK
        nvarchar InvoiceNumber
        char SupplierNip
        nvarchar SupplierName
        char BuyerNip
        date IssueDate
        date SaleDate
        date DueDate
        bit IsDueDateEstimated
        char Currency
        decimal TotalNet
        decimal TotalVat
        decimal TotalGross
        decimal PaidAmount
        datetime2 PaidAtUtc
        int PaymentStatus
        int CategoryId FK
        int CategorizationSource
        int IngestionSource
        nvarchar RawXmlBlobPath
        datetime2 ImportedAtUtc
        datetime2 UpdatedAtUtc
    }

    InvoiceLines {
        uniqueidentifier Id PK
        uniqueidentifier InvoiceId FK
        int LineNumber
        nvarchar ProductName
        nvarchar NormalizedProductName
        nvarchar UnitOfMeasure
        decimal Quantity
        decimal UnitNetPrice
        decimal NetAmount
        nvarchar VatRateCode
        decimal VatAmount
        decimal GrossAmount
    }

    SalesImportBatches {
        uniqueidentifier Id PK
        nvarchar FileName
        char CsvSha256Hash UK
        nvarchar RawCsvBlobPath
        date DateFrom
        date DateTo
        int RowCount
        datetime2 ImportedAtUtc
    }

    SalesRecords {
        uniqueidentifier Id PK
        uniqueidentifier BatchId FK
        date SaleDate
        nvarchar ReceiptNumber
        nvarchar ProductName
        nvarchar NormalizedProductName
        decimal Quantity
        decimal NetSales
        decimal GrossSales
        decimal DiscountAmount
        decimal GrossWithoutDiscount
        decimal PosProfit
        decimal TheoreticalCost
        int SalesCategory
    }

    SalesProductRules {
        uniqueidentifier Id PK
        int MatchType
        nvarchar Pattern
        int TargetSalesCategory
        int Priority
        bit IsActive
        datetime2 CreatedAtUtc
    }

    KsefSyncLogs {
        uniqueidentifier Id PK
        datetime2 StartedAtUtc
        datetime2 CompletedAtUtc
        int Status
        int FetchedCount
        int ImportedCount
        int SkippedDuplicateCount
        nvarchar ErrorMessage
    }
```

---

## 3. Architectural Decision Records (ADRs)

### ADR-01: Hybrid Persistence — EF Core 8 (Write) + Dapper & Raw T-SQL (Read)
- **Context:** Profitics enforces strict invariants when creating invoices, tracking payments, and enforcing idempotency, while its reporting views require SQL window functions (`LAG()`, `SUM() OVER ()`) and multi-table aggregations (`CostCategories` + `Invoices` + `DailySalesRecords`).
- **Decision:** Use **EF Core 8** (Code-First with Fluent API and Migrations) exclusively for command/write flows and CRUD operations, and **Dapper + hand-crafted T-SQL** inside `AnalyticsReadRepository` for analytical queries.
- **Consequences:** EF Core prevents domain boundary leaks and handles schema evolution cleanly; Dapper avoids LINQ translation bottlenecks for `LAG()` window queries and maps directly to immutable read DTOs with minimal allocations.

### ADR-02: Azure Blob Storage (Azurite) for Raw XML & CSV Archival
- **Context:** Polish accounting workflows require retaining original KSeF XML invoices and source GoPOS CSV files for auditability and reprocessing. Storing large XML/CSV payloads in `NVARCHAR(MAX)` or `VARBINARY(MAX)` inflates SQL Server data files and evicts hot transactional pages from the buffer pool.
- **Decision:** Store raw XML files in container `raw-invoices` and raw CSV files in `raw-sales-reports` via `Azure.Storage.Blobs`, backed locally by **Azurite** in Docker Compose. SQL Server stores only the deterministic `RawXmlBlobPath` / `RawCsvBlobPath` and `Sha256Hash`.
- **Consequences:** Clean separation of structured queryable metadata from immutable document blobs; zero code changes required when migrating from Azurite to Azure Blob Storage in production.

### ADR-03: Hangfire with SQL Server Storage for Background Jobs
- **Context:** Periodic KSeF synchronization and nightly overdue payment transitions must run reliably across application restarts without adding operational complexity (e.g., RabbitMQ/Redis) for a modular monolith.
- **Decision:** Use **Hangfire** configured with `Hangfire.SqlServer` (isolated `hangfire` schema inside MS SQL Server) and expose `/hangfire` dashboard.
- **Consequences:** Automatic persistent retries, cron scheduling, and operational observability out of the box within a 3-container Docker Compose topology (`mssql`, `azurite`, `web`).

### ADR-04: Result Pattern & `.NET 8 TimeProvider`
- **Context:** Expected validation failures (invalid NIP checksum, malformed XML, duplicate invoice hash, overpayment) are normal control flow, not exceptional infrastructure crashes. Additionally, payment due dates and overdue transitions depend on wall-clock time.
- **Decision:** Return `Result` / `Result<T>` with structured `Error(Code, Message, ErrorType)` across Domain and Application layers, and inject `.NET 8 TimeProvider` everywhere current date/time is needed.
- **Consequences:** Explicit error mapping to HTTP status codes (`400`, `404`, `409`, `422`), zero exception stack-trace overhead on expected rejections, and 100% deterministic unit tests using `FakeTimeProvider`.

### ADR-05: Open-Source Package Governance (CQRS-lite & FluentAssertions 6.12.2)
- **Context:** Recent commercial license transitions in popular .NET OSS libraries (such as MediatR and FluentAssertions v8+) introduce licensing uncertainty for portfolio and commercial codebases.
- **Decision:** Implement minimal, zero-dependency `ICommandHandler<TCommand, TResult>` and `IQueryHandler<TQuery, TResult>` interfaces directly inside `Profitics.Application.Common.Messaging` (registered via standard `Microsoft.Extensions.DependencyInjection`), and explicitly pin `FluentAssertions` to `6.12.2` (Apache-2.0 license).
- **Consequences:** Zero licensing friction, full transparency in handler registration, and simpler stack traces in debugging and unit tests.

---

## 4. MS SQL Server 2022 Database Schema & Indexing Strategy

### Table Specifications

#### 1. `dbo.CostCategories`
| Column | SQL Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `INT IDENTITY(1,1)` | `PK` | Stable surrogate key |
| `Code` | `NVARCHAR(50)` | `NOT NULL`, `UQ` | e.g., `KITCHEN`, `BAR`, `UNASSIGNED` |
| `Name` | `NVARCHAR(100)` | `NOT NULL` | Polish UI name (`Kuchnia`, `Bar`, etc.) |
| `SalesGroupCorrelation` | `INT` | `NOT NULL` | `0=None`, `1=Kitchen`, `2=Bar` |
| `IsSystem` | `BIT` | `NOT NULL` | Prevents deletion of system categories |
| `DisplayOrder` | `INT` | `NOT NULL` | UI sort order |

#### 2. `dbo.CategorizationRules`
| Column | SQL Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `UNIQUEIDENTIFIER` | `PK` | |
| `RuleType` | `INT` | `NOT NULL` | `1=SupplierNip`, `2=ProductKeyword` |
| `Pattern` | `NVARCHAR(200)` | `NOT NULL` | 10-digit NIP or case-insensitive keyword |
| `TargetCategoryId` | `INT` | `NOT NULL`, `FK -> CostCategories(Id)` | `ON DELETE RESTRICT` |
| `Priority` | `INT` | `NOT NULL` | Lower runs first |
| `IsActive` | `BIT` | `NOT NULL` | |
| `CreatedAtUtc` | `DATETIME2(3)` | `NOT NULL` | |

#### 3. `dbo.Invoices`
| Column | SQL Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `UNIQUEIDENTIFIER` | `PK` | |
| `KsefNumber` | `NVARCHAR(64)` | `NULL` | Filtered unique index when `NOT NULL` |
| `XmlSha256Hash` | `CHAR(64)` | `NOT NULL` | Unique index for idempotency |
| `InvoiceNumber` | `NVARCHAR(128)` | `NOT NULL` | From `Fa/P_2` |
| `SupplierNip` | `CHAR(10)` | `NOT NULL` | Normalized 10 digits |
| `SupplierName` | `NVARCHAR(256)` | `NOT NULL` | From `Podmiot1` |
| `BuyerNip` | `CHAR(10)` | `NULL` | Optional `Podmiot2` |
| `IssueDate` | `DATE` | `NOT NULL` | From `Fa/P_1` |
| `SaleDate` | `DATE` | `NULL` | From `Fa/P_6` |
| `DueDate` | `DATE` | `NOT NULL` | Resolved payment deadline |
| `IsDueDateEstimated` | `BIT` | `NOT NULL` | `1` if fallback `+14d` used |
| `Currency` | `CHAR(3)` | `NOT NULL` | Default `'PLN'` |
| `TotalNet` | `DECIMAL(18,2)` | `NOT NULL` | |
| `TotalVat` | `DECIMAL(18,2)` | `NOT NULL` | |
| `TotalGross` | `DECIMAL(18,2)` | `NOT NULL` | |
| `PaidAmount` | `DECIMAL(18,2)` | `NOT NULL` | Default `0.00` |
| `PaidAtUtc` | `DATETIME2(3)` | `NULL` | |
| `PaymentStatus` | `INT` | `NOT NULL` | `1=Unpaid, 2=PartiallyPaid, 3=Paid, 4=Overdue` |
| `CategoryId` | `INT` | `NOT NULL`, `FK -> CostCategories(Id)` | `ON DELETE RESTRICT` |
| `CategorizationSource` | `INT` | `NOT NULL` | `1=SupplierNipRule, 2=KeywordRule, 3=FallbackUnassigned, 4=ManualOverride` |
| `IngestionSource` | `INT` | `NOT NULL` | `1=ManualUpload, 2=KsefApi, 3=DemoSeeder` |
| `RawXmlBlobPath` | `NVARCHAR(500)` | `NOT NULL` | Blob URI / path in `raw-invoices` |
| `ImportedAtUtc` | `DATETIME2(3)` | `NOT NULL` | |
| `UpdatedAtUtc` | `DATETIME2(3)` | `NOT NULL` | |

#### 4. `dbo.InvoiceLines`
| Column | SQL Type | Constraints | Notes |
| :--- | :--- | :--- | :--- |
| `Id` | `UNIQUEIDENTIFIER` | `PK` | |
| `InvoiceId` | `UNIQUEIDENTIFIER` | `NOT NULL`, `FK -> Invoices(Id)` | `ON DELETE CASCADE` |
| `LineNumber` | `INT` | `NOT NULL` | `NrWierszaFa` |
| `ProductName` | `NVARCHAR(512)` | `NOT NULL` | Raw `P_7` |
| `NormalizedProductName` | `NVARCHAR(512)` | `NOT NULL` | Trimmed, collapsed whitespace, upper-invariant |
| `UnitOfMeasure` | `NVARCHAR(32)` | `NOT NULL` | `P_8A` |
| `Quantity` | `DECIMAL(18,4)` | `NOT NULL` | `P_8B` |
| `UnitNetPrice` | `DECIMAL(18,4)` | `NOT NULL` | `P_9A` (4 decimals prevent drift rounding noise) |
| `NetAmount` | `DECIMAL(18,2)` | `NOT NULL` | `P_11` |
| `VatRateCode` | `NVARCHAR(10)` | `NOT NULL` | `P_12` |
| `VatAmount` | `DECIMAL(18,2)` | `NOT NULL` | |
| `GrossAmount` | `DECIMAL(18,2)` | `NOT NULL` | |

#### 5. `dbo.SalesImportBatches`, `dbo.SalesRecords` & `dbo.SalesProductRules`
- `SalesImportBatches`: `Id (PK)`, `FileName (NVARCHAR(260))`, `CsvSha256Hash (CHAR(64) UQ)`, `RawCsvBlobPath (NVARCHAR(500))`, `DateFrom (DATE)`, `DateTo (DATE)`, `RowCount (INT)`, `ImportedAtUtc (DATETIME2(3))`.
- `SalesRecords`: `Id (PK)`, `BatchId (FK -> SalesImportBatches ON DELETE CASCADE)`, `SaleDate (DATE)`, `ReceiptNumber (NVARCHAR(64))`, `ProductName (NVARCHAR(256))`, `NormalizedProductName (NVARCHAR(256))`, `Quantity (DECIMAL(10,3))`, `NetSales (DECIMAL(18,2))`, `GrossSales (DECIMAL(18,2))`, `DiscountAmount (DECIMAL(18,2))`, `GrossWithoutDiscount (DECIMAL(18,2))`, `PosProfit (DECIMAL(18,2))`, `TheoreticalCost (DECIMAL(18,2))`, `SalesCategory (INT: 0=Unmapped, 1=Kitchen, 2=Bar, 3=Packaging, 4=Excluded)`.
- `SalesProductRules`: `Id (PK)`, `MatchType (INT: 1=ExactNormalizedName, 2=KeywordContains)`, `Pattern (NVARCHAR(256))`, `TargetSalesCategory (INT)`, `Priority (INT)`, `IsActive (BIT)`, `CreatedAtUtc (DATETIME2(3))`.

#### 6. `dbo.KsefSyncLogs`
- `Id (PK)`, `StartedAtUtc (DATETIME2(3))`, `CompletedAtUtc (DATETIME2(3) NULL)`, `Status (INT)`, `FetchedCount (INT)`, `ImportedCount (INT)`, `SkippedDuplicateCount (INT)`, `ErrorMessage (NVARCHAR(2000) NULL)`.

### Strategic Indexes & Performance Rationale

| Index Name | Table & Definition | Purpose |
| :--- | :--- | :--- |
| `UX_Invoices_XmlSha256Hash` | `Invoices (XmlSha256Hash) UNIQUE` | Enforces XML content idempotency at DB level |
| `UX_Invoices_KsefNumber` | `Invoices (KsefNumber) UNIQUE WHERE KsefNumber IS NOT NULL` | Enforces KSeF reference uniqueness while permitting multiple `NULL` manual pre-KSeF uploads |
| `IX_Invoices_IssueDate_CategoryId` | `Invoices (IssueDate, CategoryId) INCLUDE (TotalNet, TotalVat, TotalGross)` | Covering index for Cost Summary and Food/Beverage Cost % date-range aggregations |
| `IX_Invoices_PaymentStatus_DueDate` | `Invoices (PaymentStatus, DueDate) INCLUDE (TotalGross, PaidAmount, SupplierName, InvoiceNumber)` | Covering index for 7/14-day liabilities and nightly overdue sweep |
| `IX_Invoices_SupplierNip_IssueDate` | `Invoices (SupplierNip, IssueDate, ImportedAtUtc) INCLUDE (InvoiceNumber, SupplierName)` | Supports chronological partitioning for `LAG()` price drift queries |
| `IX_InvoiceLines_InvoiceId_Product` | `InvoiceLines (InvoiceId, NormalizedProductName, UnitOfMeasure) INCLUDE (ProductName, UnitNetPrice, LineNumber)` | Covering index for `LAG()` join without key lookups |
| `UX_SalesImportBatches_CsvSha256Hash` | `SalesImportBatches (CsvSha256Hash) UNIQUE` | Prevents re-importing identical CSV files |
| `UX_SalesRecords_SaleDate_Receipt_Product` | `SalesRecords (SaleDate, ReceiptNumber, NormalizedProductName) UNIQUE` | Natural GoPOS idempotency key preventing double-counting on overlapping CSV exports |
| `IX_SalesRecords_SaleDate_SalesCategory` | `SalesRecords (SaleDate, SalesCategory) INCLUDE (NetSales, GrossSales, DiscountAmount, TheoreticalCost)` | Covering index for Food/Beverage Cost %, discount totals, and POS recipe cost comparison |

---

## 5. Reference Dapper T-SQL Queries

### 5.1 Cost Summary by Category (`GetCostSummaryByCategory`)

```sql
WITH CategoryTotals AS (
    SELECT
        c.Id AS CategoryId,
        c.Code AS CategoryCode,
        c.Name AS CategoryName,
        c.DisplayOrder,
        COUNT(i.Id) AS InvoiceCount,
        COALESCE(SUM(i.TotalNet), 0.00) AS TotalNet,
        COALESCE(SUM(i.TotalVat), 0.00) AS TotalVat,
        COALESCE(SUM(i.TotalGross), 0.00) AS TotalGross
    FROM dbo.CostCategories c
    LEFT JOIN dbo.Invoices i
        ON i.CategoryId = c.Id
        AND i.IssueDate >= @DateFrom
        AND i.IssueDate <= @DateTo
    GROUP BY c.Id, c.Code, c.Name, c.DisplayOrder
)
SELECT
    CategoryId,
    CategoryCode,
    CategoryName,
    InvoiceCount,
    TotalNet,
    TotalVat,
    TotalGross,
    CASE
        WHEN SUM(TotalNet) OVER () = 0 THEN CAST(0.00 AS DECIMAL(5,2))
        ELSE CAST(ROUND((TotalNet * 100.0) / SUM(TotalNet) OVER (), 2) AS DECIMAL(5,2))
    END AS SharePercent
FROM CategoryTotals
WHERE InvoiceCount > 0 OR CategoryCode <> 'UNASSIGNED'
ORDER BY DisplayOrder ASC;
```

### 5.2 Food Cost %, Beverage Cost %, Discounts & Theoretical Cost (`GetFoodAndBeverageCostKpis`)

```sql
WITH CostAgg AS (
    SELECT
        COALESCE(SUM(CASE WHEN c.SalesGroupCorrelation = 1 THEN i.TotalNet ELSE 0 END), 0.00) AS KitchenCostsNet,
        COALESCE(SUM(CASE WHEN c.SalesGroupCorrelation = 2 THEN i.TotalNet ELSE 0 END), 0.00) AS BarCostsNet,
        COALESCE(SUM(i.TotalNet), 0.00) AS TotalCostsNet
    FROM dbo.Invoices i
    INNER JOIN dbo.CostCategories c ON c.Id = i.CategoryId
    WHERE i.IssueDate >= @DateFrom AND i.IssueDate <= @DateTo
),
SalesAgg AS (
    SELECT
        COALESCE(SUM(CASE WHEN s.SalesCategory = 1 THEN s.NetSales ELSE 0 END), 0.00) AS KitchenSalesNet,
        COALESCE(SUM(CASE WHEN s.SalesCategory = 2 THEN s.NetSales ELSE 0 END), 0.00) AS BarSalesNet,
        COALESCE(SUM(CASE WHEN s.SalesCategory = 3 THEN s.NetSales ELSE 0 END), 0.00) AS PackagingSalesNet,
        COALESCE(SUM(CASE WHEN s.SalesCategory = 4 THEN s.NetSales ELSE 0 END), 0.00) AS ExcludedSalesNet,
        COALESCE(SUM(CASE WHEN s.SalesCategory = 0 THEN s.NetSales ELSE 0 END), 0.00) AS UnmappedSalesNet,
        COALESCE(SUM(CASE WHEN s.SalesCategory <> 4 THEN s.NetSales ELSE 0 END), 0.00) AS TotalEligibleSalesNet,
        COALESCE(SUM(s.DiscountAmount), 0.00) AS TotalDiscountAmount,
        COALESCE(SUM(s.TheoreticalCost), 0.00) AS TotalTheoreticalPosCost
    FROM dbo.SalesRecords s
    WHERE s.SaleDate >= @DateFrom AND s.SaleDate <= @DateTo
)
SELECT
    c.KitchenCostsNet,
    s.KitchenSalesNet,
    CAST(ROUND((c.KitchenCostsNet * 100.0) / NULLIF(s.KitchenSalesNet, 0), 2) AS DECIMAL(7,2)) AS FoodCostPercent,
    c.BarCostsNet,
    s.BarSalesNet,
    CAST(ROUND((c.BarCostsNet * 100.0) / NULLIF(s.BarSalesNet, 0), 2) AS DECIMAL(7,2)) AS BeverageCostPercent,
    c.TotalCostsNet,
    s.PackagingSalesNet,
    s.ExcludedSalesNet,
    s.UnmappedSalesNet,
    s.TotalEligibleSalesNet,
    s.TotalDiscountAmount,
    s.TotalTheoreticalPosCost,
    (c.KitchenCostsNet + c.BarCostsNet) AS ActualKitchenAndBarCostNet,
    (c.KitchenCostsNet + c.BarCostsNet) - s.TotalTheoreticalPosCost AS CostVarianceAmount
FROM CostAgg c
CROSS JOIN SalesAgg s;
```

### 5.3 Supplier Price Drift Alerts (`GetPriceDriftAlerts`)

> **Design Note:** Notice that `LAG()` executes in `PriceHistory` **before** filtering `IssueDate BETWEEN @DateFrom AND @DateTo`. This guarantees that if a product cost `40.00 PLN` on Jan 28 and `46.00 PLN` on Feb 02 (+15%), querying February still accurately detects the Feb 02 price spike!

```sql
WITH PriceHistory AS (
    SELECT
        i.Id AS InvoiceId,
        i.InvoiceNumber,
        i.SupplierNip,
        i.SupplierName,
        i.IssueDate,
        il.ProductName,
        il.NormalizedProductName,
        il.UnitOfMeasure,
        il.UnitNetPrice AS CurrentUnitNetPrice,
        LAG(il.UnitNetPrice) OVER (
            PARTITION BY i.SupplierNip, il.NormalizedProductName, il.UnitOfMeasure
            ORDER BY i.IssueDate ASC, i.ImportedAtUtc ASC, il.LineNumber ASC
        ) AS PreviousUnitNetPrice,
        LAG(i.IssueDate) OVER (
            PARTITION BY i.SupplierNip, il.NormalizedProductName, il.UnitOfMeasure
            ORDER BY i.IssueDate ASC, i.ImportedAtUtc ASC, il.LineNumber ASC
        ) AS PreviousIssueDate,
        LAG(i.InvoiceNumber) OVER (
            PARTITION BY i.SupplierNip, il.NormalizedProductName, il.UnitOfMeasure
            ORDER BY i.IssueDate ASC, i.ImportedAtUtc ASC, il.LineNumber ASC
        ) AS PreviousInvoiceNumber
    FROM dbo.InvoiceLines il
    INNER JOIN dbo.Invoices i ON i.Id = il.InvoiceId
    WHERE il.UnitNetPrice > 0
)
SELECT
    InvoiceId,
    InvoiceNumber,
    SupplierNip,
    SupplierName,
    IssueDate,
    PreviousInvoiceNumber,
    PreviousIssueDate,
    ProductName,
    UnitOfMeasure,
    PreviousUnitNetPrice,
    CurrentUnitNetPrice,
    CAST(ROUND(((CurrentUnitNetPrice - PreviousUnitNetPrice) / PreviousUnitNetPrice) * 100.0, 2) AS DECIMAL(7,2)) AS PriceChangePercent
FROM PriceHistory
WHERE PreviousUnitNetPrice IS NOT NULL
  AND PreviousUnitNetPrice > 0
  AND IssueDate >= @DateFrom
  AND IssueDate <= @DateTo
  AND ((CurrentUnitNetPrice - PreviousUnitNetPrice) / PreviousUnitNetPrice) * 100.0 > @ThresholdPercent
ORDER BY PriceChangePercent DESC, IssueDate DESC;
```

---

## 6. Web UI, REST API Surface & Docker Topology

### 6.1 Polish MVC Razor Pages (`Profitics.Web`)
| Route | Page Title (Polish) | Features |
| :--- | :--- | :--- |
| `/` (`Dashboard/Index`) | `Panel Kontrolny` | Default rolling **30-day** window (with presets), KPI cards (`Food Cost %`, `Beverage Cost %`, `Suma rabatów`, `Koszt KSeF vs Receptury GoPOS`, `Przeterminowane`), Chart.js Doughnut (cost structure), Chart.js Line (3-month Food/Beverage Cost % trend), 7/14-day liabilities table, latest >5% price alerts widget. |
| `/Invoices` | `Faktury i Płatności` | Filter by status (`Nieopłacone`, `Częściowo opłacone`, `Opłacone`, `Przeterminowane`), category, supplier, date range; **1-click `"Oznacz jako opłaconą"`** button; inline category dropdown; modal/form for partial payment. |
| `/Uploads` | `Import XML (KSeF) i CSV (GoPOS)` | Multi-file KSeF XML upload form + GoPOS 10-column CSV upload with optional column mapping inputs + manual `"Synchronizuj z KSeF"` button + sync log status history. |
| `/PriceAlerts` | `Alerty Cenowe (>5%)` | Full table of supplier unit price increases (`Poprzednia cena` -> `Nowa cena`, `% wzrostu`, supplier, invoice links, date range filter). |
| `/Rules` | `Reguły Kategoryzacji` | Manage invoice `SupplierNip` / `ProductKeyword` rules AND **GoPOS `SalesProductRules`** (mapping unmapped POS products like `Napiwek` -> `Wykluczone`, `Kawa` -> `Bar`, etc.). |

### 6.2 REST API Endpoints (`/api/v1/...`, Swagger Enabled)
| Method | Endpoint | Purpose |
| :--- | :--- | :--- |
| `GET` | `/api/v1/invoices` | Paginated/filtered list of invoices |
| `GET` | `/api/v1/invoices/{id:guid}` | Full invoice detail with `FaWiersz` lines |
| `POST` | `/api/v1/invoices/upload-xml` | Multipart upload of one or more KSeF XML files |
| `POST` | `/api/v1/invoices/{id:guid}/pay` | One-click full payment (`MarkInvoiceAsPaid`) |
| `POST` | `/api/v1/invoices/{id:guid}/payments` | Record partial payment (`Amount`) |
| `PATCH` | `/api/v1/invoices/{id:guid}/category` | Manual category override (+ optional NIP rule creation) |
| `GET` | `/api/v1/liabilities/upcoming` | Upcoming & overdue obligations (`?days=7` or `14`) |
| `POST` | `/api/v1/sales/upload-csv` | Upload GoPOS sales CSV (+ optional column mapping) |
| `GET` | `/api/v1/analytics/cost-summary` | Cost breakdown by category (`?dateFrom=&dateTo=`) |
| `GET` | `/api/v1/analytics/food-cost` | Food Cost %, Beverage Cost % & monthly series |
| `GET` | `/api/v1/analytics/price-alerts` | `LAG()` price drift alerts (`?thresholdPercent=5`) |
| `GET` | `/api/v1/categorization-rules` | List rules; `POST` create; `DELETE /{id}` remove |
| `POST` | `/api/v1/ksef/sync` | Trigger manual KSeF sync |
| `GET` | `/health` | Readiness check verifying MS SQL & Blob connectivity |

### 6.3 Docker Compose Topology (`docker-compose.yml`)
1. **`mssql` (`mcr.microsoft.com/mssql/server:2022-latest`):**
   - Port `1433:1433`, named volume `mssql_data`, environment `ACCEPT_EULA=Y`, `MSSQL_SA_PASSWORD=${MSSQL_SA_PASSWORD}`, SQLCMD healthcheck.
2. **`azurite` (`mcr.microsoft.com/azure-storage/azurite:latest`):**
   - Ports `10000:10000` (Blob), `10001:10001` (Queue), `10002:10002` (Table), named volume `azurite_data`, command `azurite --blobHost 0.0.0.0 --queueHost 0.0.0.0 --tableHost 0.0.0.0 --skipApiVersionCheck`.
3. **`web` (Multi-stage .NET 8 SDK build -> ASP.NET Core 8 runtime):**
   - Port `8080:8080`, depends on healthy `mssql` and started `azurite`, runs EF Core migrations + `DemoDataSeeder` on startup when `DemoMode__Enabled=true`.
