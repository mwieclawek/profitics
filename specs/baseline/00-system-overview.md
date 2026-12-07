# Baseline 00 — System Overview, Architecture & Layer Boundaries

- **Baseline Status:** Synchronized with code (`2026-12-07`)
- **Target Stack:** .NET 8 (LTS), C# 12, ASP.NET Core MVC + Web API, MS SQL Server 2022, EF Core 8 (`8.0.11`), Dapper (`2.1.35`), Hangfire (`1.8.17`), Azurite / Azure.Storage.Blobs (`12.22.2`), Photino.NET (`3.2.3`), QuestPDF (`2024.12.2`), CsvHelper (`33.0.1`), FluentValidation (`11.11.0`)

---

## 1. Solution Structure (`Profitics.sln`)

`Profitics` is a **Clean Architecture / Modular Monolith** with 5 source projects and 2 test projects (`Directory.Build.props` sets `net8.0`, `LangVersion 12.0`, `Nullable=enable`, `ImplicitUsings=enable`, `Deterministic=true`):

```text
Profitics.Desktop (Photino.NET) ──► Profitics.Web (MVC + REST API + Hangfire + Swagger)
                                           │                        │
                                           ▼                        ▼
                              Profitics.Infrastructure ──► Profitics.Application
                                           │                        │
                                           └──────────► Profitics.Domain ◄──┘
```

| Project | Role | Actual NuGet / Project Dependencies | Compiler / Build Flags |
| :--- | :--- | :--- | :--- |
| `src/Profitics.Domain` | Entities, Value Objects, Enums, `Result<T>`, `PolishTimeHelper`, `ProductNameNormalizer` | Pure .NET 8 BCL (zero packages) | `TreatWarningsAsErrors=true` |
| `src/Profitics.Application` | CQRS-lite (`ICommandHandler<,>`, `IQueryHandler<,>`), Ports, Models, Requests, Handlers, Validators | `Profitics.Domain`, `FluentValidation 11.11.0`, `FluentValidation.DependencyInjectionExtensions 11.11.0`, `Microsoft.Extensions.Logging.Abstractions 8.0.2` | `TreatWarningsAsErrors=true` |
| `src/Profitics.Infrastructure` | EF Core 8, Dapper, KSeF 2.0 HTTP/XAdES/XML, Storage (Azurite & LocalFS), Security, Exports, Seeders, Hangfire Jobs | `Profitics.Application`, EF Core SqlServer & Design `8.0.11`, Dapper, CsvHelper, Azure.Storage.Blobs, Hangfire, Http.Resilience `8.10.0`, DataProtection & Identity.Core `8.0.11`, QuestPDF `2024.12.2`, System.Security.Cryptography.Xml `8.0.2`, System.Text.Encoding.CodePages `8.0.0` | Default |
| `src/Profitics.Web` | Razor MVC (PL), REST API (`ProblemDetails`), Cookie Auth, `MustChangePasswordMiddleware`, Swagger, Hangfire Dashboard, PWA | `Profitics.Application`, `Profitics.Infrastructure`, `Swashbuckle.AspNetCore 6.9.0`, `EF Core Design 8.0.11` | `GenerateDocumentationFile=true`, `NoWarn=1591` |
| `src/Profitics.Desktop` | Native Photino.NET desktop shell booting `ProfiticsWebAppBuilder` on `http://127.0.0.1:0` | `Profitics.Web`, `Photino.NET 3.2.3` | `OutputType=WinExe` |
| `tests/Profitics.UnitTests` | London School isolated unit tests (27 files, 118 methods / 164 cases) | `Domain`, `Application`, `Infrastructure`, `Web`, `xUnit 2.9.2`, `FluentAssertions 6.12.2`, `NSubstitute 5.3.0`, `TimeProvider.Testing 8.10.0` | `RollForward=Major` |
| `tests/Profitics.IntegrationTests` | Chicago School integration tests (5 files, 15 methods) | `Domain`, `Application`, `Infrastructure`, `Web`, `Testcontainers.MsSql 4.17.0`, `Mvc.Testing 8.0.11`, `FluentAssertions 6.12.2`, `TimeProvider.Testing 8.10.0` | `RollForward=Major` |

---

## 2. Database Schema Summary (MS SQL Server 2022 — 10 Tables)

Managed via EF Core Code-First (`AppDbContext`) with two applied migrations:
- `20261130225713_InitialCreate`
- `20261201151659_Iteration2_AuthKsefManualCosts`

| Table | Entity | Primary Key | Key Constraints / Indexes |
| :--- | :--- | :--- | :--- |
| `dbo.CostCategories` | `CostCategory` | `int` (`IDENTITY`) | `UX_CostCategories_Code` (`Code`), 7 seeded system categories |
| `dbo.CategorizationRules` | `CategorizationRule` | `uniqueidentifier` | `IX_CategorizationRules_Type_Active_Priority` |
| `dbo.Invoices` | `Invoice` | `uniqueidentifier` | `UX_Invoices_XmlSha256Hash` (`WHERE XmlSha256Hash IS NOT NULL`), `UX_Invoices_KsefNumber` (`WHERE KsefNumber IS NOT NULL`), covering indexes for IssueDate/Category, PaymentStatus/DueDate, SupplierNip/IssueDate |
| `dbo.InvoiceLines` | `InvoiceLine` | `uniqueidentifier` | FK `Invoices(Id)` CASCADE, `IX_InvoiceLines_InvoiceId_Product` |
| `dbo.SalesImportBatches` | `SalesImportBatch` | `uniqueidentifier` | `UX_SalesImportBatches_CsvSha256Hash` |
| `dbo.SalesRecords` | `SalesRecord` | `uniqueidentifier` | `UX_SalesRecords_SaleDate_Receipt_Product`, `IX_SalesRecords_SaleDate_SalesCategory` |
| `dbo.SalesProductRules` | `SalesProductRule` | `uniqueidentifier` | `IX_SalesProductRules_Active_MatchType_Priority`, 20 seeded rules |
| `dbo.KsefSyncLogs` | `KsefSyncLog` | `uniqueidentifier` | `IX_KsefSyncLogs_StartedAtUtc` (DESC) |
| `dbo.AppUsers` | `AppUser` | `uniqueidentifier` | `UX_AppUsers_Email` |
| `dbo.KsefConfigurations` | `KsefConfiguration` | `int` (`ValueGeneratedNever`, `Id = 1`) | Singleton configuration row |

---

## 3. Baseline Requirements (`REQ-SYS-*`)

| ID | Description | Implementation Reference |
| :--- | :--- | :--- |
| `REQ-SYS-01` | Clean Architecture dependency direction (`Domain` pure BCL; `Application` free of EF/ASP.NET). | `src/Profitics.Domain/*.csproj`, `src/Profitics.Application/*.csproj` |
| `REQ-SYS-02` | Functional `Result` / `Result<T>` mapped via `ApiResultExtensions.ToProblemResult` to RFC 7807 `ProblemDetails` (`400`, `404`, `409`, `503`, `500`). | `Result.cs`, `ApiResultExtensions.cs` |
| `REQ-SYS-03` | Startup runs EF Core `MigrateAsync` (`Database:AutoMigrateOnStartup=true`), `SystemBaselineSeeder`, optional `DemoDataSeeder`, and Hangfire recurring jobs (`ksef-sync-job`, `overdue-invoices-job`). | `ProfiticsWebAppBuilder.cs` |
| `REQ-SYS-04` | `/health` endpoint checks SQL Server connectivity anonymously (`DatabaseHealthCheck`). | `ProfiticsWebAppBuilder.cs` |

---

## 4. Known Technical Debt / Audited Gaps (Baseline Snapshot)

1. **Missing `/Dashboard/Error` action & view:** `ProfiticsWebAppBuilder.cs:280` sets `UseExceptionHandler("/Dashboard/Error")`, but `DashboardController` has no `Error` action or view.
2. **HTTP `422` not mapped:** `ApiResultExtensions.ToProblemResult` maps `ErrorType.Validation` to `400 Bad Request` (no `422 Unprocessable Entity` mapping exists).
3. **`/health` omits Blob Storage:** `DatabaseHealthCheck` verifies SQL Server only; no Blob connectivity probe is registered.
4. **Unused FluentValidation validators:** 4 `IValidator<T>` classes are registered in DI (`UploadInvoiceXmlCommandValidator`, `CreateManualExpenseCommandValidator`, `CreateCategorizationRuleCommandValidator`, `RecordPartialPaymentCommandValidator`) but never invoked by handlers or controllers.
5. **Language drift in C# error messages:** Polish strings appear in `DomainErrors.Auth`, `DomainErrors.KsefConfig`, `CreateManualExpenseCommandHandler/Validator`, `SaveKsefConfigurationCommandHandler`, `MustChangePasswordMiddleware`, `ProfiticsWebAppBuilder`, `KsefSettingsApiController`, and `Profitics.Desktop/Program.cs`.
6. **Zero `[Trait("Requirement", ...)]` attributes on pre-SDD tests:** Existing 118 unit test methods and 15 integration test methods predate SDD adoption.
