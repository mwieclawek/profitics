# Profitics — Test Strategy & Verification Matrix

**Version:** 1.0 (SDD Gate — Phase 1)  
**Test Frameworks:** `xUnit`, `FluentAssertions` (`6.12.2`, Apache-2.0), `NSubstitute`, `FakeTimeProvider`, `Testcontainers.MsSql`, `WebApplicationFactory<Program>`  

---

## 1. Dual-School Testing Philosophy

Profitics explicitly applies both major unit/integration testing schools where each brings maximum engineering value:

### 1.1 London School — Isolated Unit Tests (`tests/Profitics.UnitTests`)
- **Focus:** Domain invariants, pure XML/CSV parsing behavior, Categorization Strategy priority, and Application handler orchestration in total isolation from SQL Server, Blob Storage, and HTTP networks.
- **Tooling:**
  - `xUnit` for test runner and `[Theory]` parameterized matrices.
  - `FluentAssertions` pinned at **`6.12.2`** (Apache-2.0 open-source license).
  - `NSubstitute` for mocking `IInvoiceRepository`, `ICategorizationRuleRepository`, `IBlobStorageService`, `IKsefClient`, `ISalesRepository`, `IUnitOfWork` and verifying behavioral contracts (e.g., ensuring blob upload happens before persistence, or duplicate hash short-circuits before blob upload).
  - `Microsoft.Extensions.TimeProvider.Testing.FakeTimeProvider` for deterministic testing of `Overdue` transitions and 7/14-day payment deadlines.
- **Execution Requirement:** Must run in milliseconds with zero Docker/network dependencies.

### 1.2 Classical / Chicago School — State-Based Integration Tests (`tests/Profitics.IntegrationTests`)
- **Focus:** Real state persistence, database constraints, EF Core migrations, real T-SQL execution via Dapper (especially window functions like `LAG()` and `NULLIF`), and end-to-end HTTP pipeline verification.
- **Tooling:**
  - `Testcontainers.MsSql` (`mcr.microsoft.com/mssql/server:2022-latest`) managed once per test collection via `MsSqlContainerFixture : IAsyncLifetime`.
  - Clean database reset/isolation between tests (e.g., deleting transactional rows in dependency order while keeping seeded system `CostCategories`).
  - `WebApplicationFactory<Program>` overriding SQL connection strings to the ephemeral Testcontainers MS SQL instance, with `IBlobStorageService` replaced by an in-memory/fake blob test double (or Azurite container where needed) and Hangfire/DemoSeeder disabled during test harness boot for deterministic state control.

### 1.3 Runtime Compatibility Note
Both test `.csproj` files target `<TargetFramework>net8.0</TargetFramework>` and include `<RollForward>Major</RollForward>` so `dotnet test` executes cleanly both in .NET 8 CI containers and on developer workstations running newer .NET SDKs (e.g., .NET 10 SDK) with Docker Desktop for `Testcontainers.MsSql`.

---

## 2. Unit Test Matrix (`Profitics.UnitTests`)

### 2.1 Domain & Value Objects (`Domain/`)

| ID | Test Case | Input / Scenario | Expected Outcome |
| :--- | :--- | :--- | :--- |
| `UT-DOM-01` | `Nip` valid normalization & checksum | `"PL 999-000-0014"`, `"9990000020"`, `"9990000089"` | `Nip.Create()` succeeds; `.Value` is normalized 10 digits without prefix/hyphens. |
| `UT-DOM-02` | `Nip` invalid mod-11=10 rejected | `"9990000050"` (weighted sum mod 11 == 10) | `Nip.Create()` returns `Result.Failure` (`Nip.InvalidChecksum`). |
| `UT-DOM-03` | `Nip` invalid length / non-digits | `""`, `"12345"`, `"999000001A"`, `"9990000015"` | `Nip.Create()` returns `Result.Failure`. |
| `UT-DOM-04` | `Money` rounding & arithmetic | `Money.Create(10.125m, "pln")` + `Money.Create(5.00m, "PLN")` | Currency normalized `"PLN"`; `AwayFromZero` rounds `10.125m` to `10.13m`; sum is `15.13m`. |
| `UT-DOM-05` | `Money` currency mismatch | `Add` `PLN` and `EUR` | Returns `Result.Failure(Money.CurrencyMismatch)` without throwing. |
| `UT-DOM-06` | `Invoice` payment state: `Unpaid` vs `Overdue` | `DueDate = 2026-10-10`, `PaidAmount = 0`; evaluate at `2026-10-10` vs `2026-10-11` via `FakeTimeProvider` | `Unpaid` on `2026-10-10`, `Overdue` on `2026-10-11`. |
| `UT-DOM-07` | `Invoice.RecordPartialPayment` valid | `TotalGross = 1000m`; pay `400m` then `600m` | `PartiallyPaid` after first (`PaidAmount=400`), `Paid` after second (`PaidAtUtc` set). |
| `UT-DOM-08` | `Invoice.RecordPartialPayment` overpayment & non-positive | `TotalGross = 500m`, attempt pay `500.01m` or `0m` or `-10m` | Returns `Result.Failure`; `PaidAmount` and `PaymentStatus` remain unchanged. |
| `UT-DOM-09` | `Invoice.MarkAsPaid` idempotent | Call `MarkAsPaid` on already `Paid` invoice | Succeeds without corrupting original `PaidAtUtc` or throws nothing. |
| `UT-DOM-10` | `InvoiceLine` normalization | `ProductName = "  Filet   z Łososia  Świeży "` | `NormalizedProductName == "FILET Z ŁOSOSIA ŚWIEŻY"`. |

### 2.2 KSeF XML Parser & Client (`Ksef/` & `Storage/`)

| ID | Test Case | Input / Scenario | Expected Outcome |
| :--- | :--- | :--- | :--- |
| `UT-KSEF-01` | Parse valid `FA(2)` XML invoice | Multi-line `FA(2)` invoice (`P_1`, `P_2`, `P_13_1`, `P_14_1`, `P_15`, `TerminPlatnosci/Termin`, `FaWiersz`) | Extracts supplier NIP, header totals, due date, and all lines accurately. |
| `UT-KSEF-02` | Parse valid `FA(3)` XML invoice | `FA(3)` namespace (`2025/06/25/13775`) + `TerminOpis` `"21 dni"` | Extracts schema `"FA (3)"`, computes `DueDate = IssueDate.AddDays(21)`, `IsDueDateEstimated = false`. |
| `UT-KSEF-03` | Missing `TerminPlatnosci` fallback | XML without `Platnosc/TerminPlatnosci` and `Zaplacono` not set | Sets `DueDate = IssueDate.AddDays(14)` and `IsDueDateEstimated = true`. |
| `UT-KSEF-04` | Pre-paid XML (`Zaplacono = 1`) | XML with `<Zaplacono>1</Zaplacono><DataZaplaty>2026-10-05</DataZaplaty>` | Marks `IsInitiallyPaid = true`, sets `DueDate` from `DataZaplaty`. |
| `UT-KSEF-05` | Missing `P_9A` derived from `P_11`/`P_8B` | Line has `P_8B = 5`, `P_11 = 125.00`, no `P_9A` | `UnitNetPrice` computed as `25.0000m`. |
| `UT-KSEF-06` | XXE / DTD injection payload | XML containing `<!DOCTYPE foo [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>` | Rejected immediately with `Result.Failure(KsefXml.SecurityViolation)`. |
| `UT-KSEF-07` | Malformed / non-KSeF XML | Broken tags or non-`Faktura` root element | Returns `Result.Failure(KsefXml.InvalidStructure)` cleanly without unhandled `XmlException`. |
| `UT-KSEF-08` | `UploadInvoiceXmlCommandHandler` idempotency | `IInvoiceRepository.ExistsByXmlHashAsync` returns `true` | Returns `DuplicateXmlHash` failure; `IBlobStorageService.UploadAsync` and `IUnitOfWork.SaveChangesAsync` receive **0 calls**. |
| `UT-KSEF-09` | `KsefHttpClient` 2.0 auth, 5-min overlap & Polly | Mock HTTP flow: `POST /auth/challenge` -> XAdES signed JWT -> `POST /invoices/query/metadata` (`Subject2`/`Invoicing`, `sinceUtc - 5m`) with two HTTP `503` responses followed by `200 OK` -> `GET /invoices/ksef/{nr}` | Polly retries transient `503`, queries 5-min overlap window, and downloads XML payload cleanly. |

### 2.3 Categorization Engine & Payments (`Categorization/` & `Payments/`)

| ID | Test Case | Input / Scenario | Expected Outcome |
| :--- | :--- | :--- | :--- |
| `UT-CAT-01` | `SupplierNip` rule beats keywords | Active `SupplierNip` rule for `9990000014` -> `Kuchnia`; lines contain `"Piwo"` (`Bar` keyword) | Assigns `Kuchnia` with `CategorizationSource.SupplierNipRule`. |
| `UT-CAT-02` | Weighted `ProductKeyword` tie-breaking | Unmapped NIP `9990000072` with line 1 `"Wódka 0.7L"` (`120 PLN`, `Bar`) and line 2 `"Rękawiczki nitrylowe"` (`450 PLN`, `Chemia i opakowania`) | Assigns `Chemia i opakowania` (`450 > 120`) with `CategorizationSource.KeywordRule`. |
| `UT-CAT-03` | Inactive rules ignored | Matching rule has `IsActive = false` | Rule skipped; falls through to next active rule or `Do przypisania`. |
| `UT-CAT-04` | Fallback to `Do przypisania` | Unmapped NIP + unknown product names (`"Usługa konsultingowa XYZ"`) | Assigns `UNASSIGNED` (`Do przypisania`) with `CategorizationSource.FallbackUnassigned`. |
| `UT-CAT-05` | `AssignInvoiceCategoryCommandHandler` manual override | Invoice assigned manually to `Media` with `CreateSupplierRule = true` | Updates `CategorizationSource = ManualOverride`, adds `SupplierNip` rule if none exists, calls `SaveChangesAsync()`. |
| `UT-PAY-01` | `MarkInvoiceAsPaidCommandHandler` | Valid invoice ID | Loads invoice, invokes `MarkAsPaid`, calls `IUnitOfWork.SaveChangesAsync(ct)` once. |
| `UT-PAY-02` | `MarkInvoiceAsPaidCommandHandler` not found | Unknown `Guid` | Returns `Result.Failure(Invoice.NotFound)` (`ErrorType.NotFound`). |

### 2.4 GoPOS CSV Parser (`Csv/`)

| ID | Test Case | Input / Scenario | Expected Outcome |
| :--- | :--- | :--- | :--- |
| `UT-CSV-01` | Real 10-col GoPOS CSV, single-digit dates & fractional qty | Exact 10-col format (`Data utworzenia,Numer rachunku,Produkt,...`) with `"3.09.2026"`, `"0,5"` quantity, `"26"` unpadded integer, `"21,14"`, `"-12,22"` negative profit | Parses `DateOnly(2026,9,3)`, `Quantity = 0.5m`, `NetSales = 21.14m`, `PosProfit = -12.22m`, `DiscountAmount`, `TheoreticalCost`. |
| `UT-CSV-02` | Product name normalization & in-batch duplicate merge | `"Karafka wody."`, `"b/a  piwo"` and two rows sharing `(SaleDate, ReceiptNumber, NormalizedProductName)` | Strips trailing `.` (`"Karafka wody"`), collapses double spaces (`"b/a piwo"`), aggregates quantities/amounts cleanly. |
| `UT-CSV-03` | `Windows-1250` Polish diacritics & `;` delimiter | CP1250 bytes with `;` delimiter, `"Żurek staropolski"`, `"Ilość sprzedanych"` | Transparently decodes Polish characters without mojibake and detects `;` delimiter. |
| `UT-CSV-04` | Sales category rules & optional `Kategoria` column | Rows with `"Napiwek"` (`Excluded`), `"Opakowanie na wynos"` (`Packaging`), `"Kawa z mlekiem"` (`Bar`), and CSV with `Kategoria` column | Resolves `Excluded` for tips, `Packaging` for boxes, optional `Kategoria` overrides rules. |
| `UT-CSV-05` | Missing required column | CSV missing `Wartość sprzedaży netto` / `NetSales` column | Returns `Result.Failure(SalesCsv.MissingRequiredColumn)`. |
| `UT-CSV-06` | `ImportGoPosCsvCommandHandler` duplicate hash | `ISalesRepository.ExistsBatchByHashAsync` returns `true` | Rejects with `SalesCsv.DuplicateFile`; blob storage not invoked. |

---

## 3. Integration Test Matrix (`Profitics.IntegrationTests` — Testcontainers MS SQL)

| ID | Test Case | Setup & Execution | Assertions |
| :--- | :--- | :--- | :--- |
| `IT-SQL-01` | EF Core Migrations & Seed Integrity | Boot `AppDbContext` against empty `MsSqlContainerFixture` and call `Database.MigrateAsync()` | All 8 tables + indexes created cleanly; 7 system `CostCategories` + default `SalesProductRules` exist. |
| `IT-SQL-02` | XML Hash & KSeF Number DB Idempotency | Upload same KSeF XML twice through `UploadInvoiceXmlCommandHandler`, and a second distinct XML sharing the same `KsefNumber` | First import succeeds (`201`/Success); second identical hash rejected cleanly (`DuplicateXmlHash`); duplicate `KsefNumber` rejected cleanly (`DuplicateKsefNumber`); DB row count remains `1`. |
| `IT-SQL-03` | Categorization & Rule Persistence Roundtrip | Seed NIP rule (`9990000014` -> `Kuchnia`) + keyword rule (`"Kawa"` -> `Bar`), import 2 invoices | Invoice 1 persisted with `Kuchnia` (`SupplierNipRule`), Invoice 2 persisted with `Bar` (`KeywordRule`). |
| `IT-SQL-04` | Dapper Cost Summary Query | Insert invoices across `Kuchnia` (6000 net), `Bar` (3000 net), `Media` (1000 net) in Oct 2026 + 1 invoice in Sep 2026 | `GetCostSummaryByCategory(Oct 1..Oct 31)` excludes Sep invoice, returns `60.00%`, `30.00%`, `10.00%` summing to `100.00%`. |
| `IT-SQL-05` | Food Cost %, Beverage Cost %, Tip Exclusion & Discounts | Insert Kitchen costs `3100`, Bar costs `1200`; import GoPOS sales: Kitchen `10000` (discount `200`, theoretical `2900`), Bar `5000`, `Napiwek` (`Excluded`) `1500` | `FoodCostPercent == 31.00m` (tips excluded!), `BeverageCostPercent == 24.00m`, `ExcludedSalesNet == 1500m`, `TotalDiscountAmount == 200m`, `TotalTheoreticalPosCost == 2900m`. |
| `IT-SQL-06` | Zero-Sales `NULLIF` Division Safety | Insert costs with zero rows in `SalesRecords` | Query executes cleanly without SQL divide-by-zero error; returns `FoodCostPercent == null`, `BeverageCostPercent == null`. |
| `IT-SQL-07` | GoPOS Overlapping CSV Upsert Safety | Import CSV1 (`Oct 01–05`), then CSV2 (`Oct 04–08` with updated receipt on `Oct 04`) | Unique `(SaleDate, ReceiptNumber, NormalizedProductName)` upserts cleanly with zero double-counting. |
| `IT-SQL-08` | `LAG()` Price Drift >5% vs <=5% & Cross-Month Boundary | Same supplier `9990000014`, `"FILET Z ŁOSOSIA"`:<br>- Sep 25: `50.00 PLN/kg`<br>- Oct 05: `52.50 PLN/kg` (+5.00% exactly — NO alert)<br>- Oct 15: `55.65 PLN/kg` (+6.00% vs `52.50` — ALERT)<br>Different supplier `9990000072` `"FILET Z ŁOSOSIA"` at `70.00 PLN/kg` (NO alert against `9990000014`)<br>Same supplier `"FILET Z ŁOSOSIA"` unit `"op."` vs `"kg"` (NO cross-unit alert) | Query `GetPriceDriftAlerts(Oct 01..Oct 31, threshold=5.0)` returns **exactly 1 alert** (`52.50 -> 55.65`, `+6.00%`); cross-month baseline works; `+5.00%` boundary does not false-trigger; supplier & unit partitions remain strictly isolated. |
| `IT-SQL-09` | Upcoming Liabilities (7d & 14d) & Overdue Sweep | Seed 4 invoices at `FakeTimeProvider` today `2026-10-15`: Due `Oct 10` (overdue), `Oct 18` (+3d), `Oct 25` (+10d), `Nov 05` (+21d), plus a `Paid` invoice due `Oct 17` | `GetUpcomingLiabilities(7d)` includes `Oct 10` + `Oct 18`; `14d` adds `Oct 25`; `Nov 05` and `Paid` excluded; `OverdueInvoicesJob` transitions `Oct 10` status to `Overdue`. |
| `IT-API-01` | Full HTTP API E2E Flow (`WebApplicationFactory`) | `POST /api/v1/invoices/upload-xml` (2 sequential invoices with +12% price jump) -> `POST /api/v1/sales/upload-csv` -> `GET /api/v1/analytics/price-alerts` -> `GET /api/v1/analytics/food-cost` -> `POST /api/v1/invoices/{id}/pay` | All endpoints return `200`/`201`, Swagger `/swagger/v1/swagger.json` returns `200`, payment status transitions to `Paid`, price alert returned via JSON. |
