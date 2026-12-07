# Profitics Engineering Constitution

**Status:** Active & Immutable  
**Scope:** All code, tests, infrastructure, and specifications in `Profitics`.

This document defines the non-negotiable architectural, security, persistence, testing, and language invariants of the **Profitics** platform. Any specification or code change that violates these principles must be rejected or accompanied by an explicit Architectural Decision Record (ADR).

---

## 1. Clean Architecture & Layer Boundaries

1. **Strict Inward Dependencies:**
   - **`Profitics.Domain`**: Pure `.NET 8` BCL only. Zero references to Entity Framework Core, ASP.NET Core, Hangfire, Dapper, Azure SDKs, or any external NuGet packages. `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` MUST remain enabled.
   - **`Profitics.Application`**: Depends only on `Profitics.Domain`, `FluentValidation` (and DI extensions), and `Microsoft.Extensions.Logging.Abstractions`. Zero direct references to EF Core, `SqlClient`, `HttpClient`, or ASP.NET Core MVC types. `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` MUST remain enabled.
   - **`Profitics.Infrastructure`**: Implements Application ports using EF Core 8, Dapper, Hangfire, Azure Blob Storage / LocalFileSystem, KSeF HTTP/XML/XAdES, CsvHelper, QuestPDF, and DataProtection.
   - **`Profitics.Web`**: Razor MVC + REST API controllers, cookie auth, middleware, Swagger, and Hangfire dashboard. Delegates all business orchestration to `Application` via `ICommandHandler<,>` / `IQueryHandler<,>`.
   - **`Profitics.Desktop`**: Photino.NET native shell booting `Profitics.Web` in-process on `http://127.0.0.1:0` with `Storage:Provider = "LocalFileSystem"`.
2. **CQRS-Lite & OSS License Hygiene:**
   - Use the internal `ICommandHandler<TCommand, TResult>` and `IQueryHandler<TQuery, TResult>` interfaces (`Profitics.Application.Common.Messaging`). Do NOT introduce MediatR.
   - `FluentAssertions` MUST remain pinned to `6.12.2` (Apache-2.0).
   - `QuestPDF` operates strictly under `LicenseType.Community`.
3. **Functional Errors & Deterministic Time:**
   - Expected domain and validation failures MUST return `Result` / `Result<T>` with typed `Error(Code, Message, ErrorType)` — never throw exceptions for business control flow.
   - All date/time logic MUST use injected `.NET 8 TimeProvider` (and `PolishTimeHelper.GetToday` for `Europe/Warsaw` business dates). Direct calls to `DateTime.UtcNow` / `DateTime.Now` in business logic are prohibited.

---

## 2. Security & Privacy Invariants

1. **Zero Real Taxpayer Data or Secrets in Source Control:**
   - Never commit real Polish taxpayer NIPs, PESELs, IBANs, production credentials, or live KSeF tokens. All synthetic test/demo NIPs MUST use the unassigned `999*` prefix and pass Modulo-11 validation.
   - Plaintext KSeF tokens and PKCS#12 certificate passwords MUST NEVER appear in logs, error messages, Razor HTML values, or API JSON responses.
2. **Secret Encryption at Rest:**
   - Sensitive integration secrets (KSeF tokens, certificate passwords) MUST be protected via `ISecretProtector` backed by ASP.NET Core `IDataProtectionProvider` (`SetApplicationName("Profitics")`, `PersistKeysToFileSystem` configured via `DataProtection:KeyRingPath`).
   - API/UI read models expose only `HasToken`, `MaskedToken` (`****-xxxx`), and `HasCertificate`.
3. **Authentication, Authorization & CSRF Protection:**
   - Cookie authentication (`HttpOnly`, `SameSite=Lax`, 8h sliding expiration) with global `FallbackPolicy = RequireAuthenticatedUser()`.
   - `/api/*` endpoints return JSON RFC 7807 `ProblemDetails` (`401`/`403`) rather than HTML login redirects.
   - `MustChangePasswordMiddleware` blocks access to business views/APIs until initial password change is completed.
   - **Every state-changing MVC `[HttpPost]` action MUST carry `[ValidateAntiForgeryToken]`.**
4. **Input, XML & File Storage Hardening:**
   - XML parsing MUST enforce `DtdProcessing = DtdProcessing.Prohibit`, `XmlResolver = null`, and entity/document size limits (`MaxXmlSizeBytes = 5 MB`).
   - File-system blob storage MUST enforce canonical path containment (`Path.GetFullPath` containment check) to block path-traversal attacks.

---

## 3. Database & Persistence Standards

1. **Hybrid Persistence (EF Core 8 + Dapper):**
   - **Writes & Invariants:** EF Core 8 Code-First with Fluent `IEntityTypeConfiguration<T>` and explicit Code-First Migrations (`AppDbContext`). Never share a single `DbContext` instance concurrently across parallel tasks.
   - **Analytical Reads:** Dapper + parameterized raw T-SQL (`AnalyticsReadRepository`) for window functions (`LAG()`, `SUM() OVER ()`, `NULLIF`) and multi-table reporting aggregations.
2. **Database-Level Idempotency & Constraints:**
   - Enforce uniqueness at SQL Server level via unique / filtered unique indexes (e.g., `UX_Invoices_XmlSha256Hash`, `UX_Invoices_KsefNumber`, `UX_SalesRecords_SaleDate_Receipt_Product`, `UX_AppUsers_Email`).
   - Never construct dynamic unparameterized SQL strings; use Dapper parameters or EF `FromSqlInterpolated` with escaped `LIKE` patterns.

---

## 4. Testing & Traceability Standards

1. **Dual-School Verification:**
   - **London School Unit Tests (`tests/Profitics.UnitTests`):** Fast, isolated, deterministic (`xUnit`, `FluentAssertions 6.12.2`, `NSubstitute`, `FakeTimeProvider`), zero network or Docker dependencies.
   - **Chicago School Integration Tests (`tests/Profitics.IntegrationTests`):** Real SQL Server 2022 (`Testcontainers.MsSql`), real EF Core migrations, real Dapper T-SQL, and `WebApplicationFactory<Program>` HTTP pipeline tests.
2. **Requirement Traceability:**
   - Every new or modified test MUST carry `[Trait("Requirement", "REQ-<DOMAIN>-<NR>")]` matching the governing specification.
3. **Release Quality Gate:**
   - A change is not done until `dotnet build Profitics.sln -c Release` and `dotnet test Profitics.sln -c Release --no-build` pass with 0 errors and 100% green tests.

---

## 5. Language & Localization Policy

1. **Codebase (100% English):**
   - All C# namespaces, types, methods, DTOs, database tables/columns, migration names, code comments, XML doc comments, and SDD technical specifications MUST be written in English.
   - *(Note: Existing Polish UI validation strings embedded in some legacy Domain/Application error definitions are tracked as technical debt in `specs/baseline/` and should not be expanded in new backend components unless surfaced specifically as Polish UI copy.)*
2. **User Interface & Demo Data (100% Polish):**
   - All Razor MVC views, navigation labels, badges, status descriptions, validation messages displayed in UI, PDF/CSV user exports, and synthetic demo HoReCa entities MUST be in natural Polish, formatted for `pl-PL` and `Europe/Warsaw` timezone (`PolishTimeHelper` / `PolishUiFormatter`).
