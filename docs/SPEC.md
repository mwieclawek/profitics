# Profitics — Functional & Domain Specification

**Version:** 1.0 (SDD Gate — Phase 1)  
**Target Platform:** .NET 8 (LTS), C# 12  
**Domain:** HoReCa Cost Control, Polish KSeF XML Invoice Ingestion, Payment Tracking & GoPOS Sales Analytics  

---

## 1. System Overview & Domain Context

**Profitics** is a cost-control and margin-analytics platform designed for Polish hospitality businesses (restaurants, bistros, cocktail bars, cafés). In day-to-day HoReCa operations, kitchen and bar managers struggle to reconcile purchase invoices coming from the Polish National e-Invoicing System (**KSeF** — *Krajowy System e-Faktur*) with daily Point-of-Sale (**GoPOS**) sales reports.

Profitics solves four critical operational problems:
1. **Unified Invoice Ingestion & Archival:** Parses KSeF XML invoices (`FA(2)` and `FA(3)` schemas) either via scheduled KSeF API polling or manual XML upload, guarantees idempotency, and stores immutable raw XML/CSV artifacts in Azure Blob Storage (Azurite locally).
2. **Automated Cost Categorization & Payment Discipline:** Automatically classifies incoming invoices into HoReCa cost categories (`Kuchnia`, `Bar`, `Media`, `Czynsz i stałe`, `Chemia i opakowania`, `Inne`, or fallback `Do przypisania`), tracks partial and full payments, identifies overdue obligations, and forecasts 7-day and 14-day liabilities.
3. **Food Cost % & Beverage Cost % Correlation:** Imports daily GoPOS sales CSV exports (handling Polish encodings and delimiters) and correlates categorized net invoice costs against net category sales to produce real-time **Food Cost %** and **Beverage Cost %** KPIs.
4. **Supplier Price Drift Detection:** Evaluates line-item unit net prices across chronological invoices from the same supplier (`LAG()` window analytics) to alert managers whenever a product's unit net price increases by more than **5.00%**.

---

## 2. Actors & Use Cases

### Actors
| Actor | Description |
| :--- | :--- |
| **Restaurant Manager / Owner** | Reviews KPI dashboards, uploads XML/CSV files manually, overrides categories, marks invoices as paid, manages categorization rules, and reacts to price drift alerts. |
| **Accountant / Back-Office** | Verifies payment liabilities due in 7/14 days, audits archived KSeF XMLs, and reconciles category totals. |
| **Background Scheduler (Hangfire)** | Executes recurring KSeF polling (`IKsefClient`) and daily overdue payment status sweeps. |
| **External KSeF API** | Polish Ministry of Finance e-invoice gateway (Test/Demo HTTP environment or local manual adapter). |

---

### Use Case Catalog (`UC-01` – `UC-10`)

#### `UC-01`: Manual KSeF XML Upload (UI & REST API)
- **Trigger:** Manager uploads one or multiple `.xml` invoice files via Razor UI (`/Invoices/Upload`) or `POST /api/v1/invoices/upload-xml`.
- **Preconditions:** File is non-empty, `.xml` extension or `text/xml` / `application/xml` content type, max size 5 MB per file.
- **Main Flow:**
  1. Compute SHA-256 hash (`XmlSha256Hash`, lowercase 64-char hex) of raw XML byte stream.
  2. Check idempotency against `dbo.Invoices` by `XmlSha256Hash`. If found, return `Result<ImportInvoiceResult>.Failure(InvoiceErrors.DuplicateXmlHash)` (or batch summary reporting `SkippedDuplicate`) without creating duplicate rows or blobs.
  3. Parse XML using `IKsefXmlParser` (supports `FA(2)` and `FA(3)` schemas, extracts header + `FaWiersz` lines).
  4. If `KsefNumber` is present in the XML/envelope, check idempotency by `KsefNumber`. If already exists, return duplicate conflict result.
  5. Upload raw XML payload to Azurite Blob Storage container `raw-invoices` under deterministic path `{yyyy}/{MM}/{XmlSha256Hash}.xml`.
  6. Execute `ICategorizationEngine` to determine initial `CategoryId` and `CategorizationSource`.
  7. Evaluate initial `PaymentStatus` against `TimeProvider.GetUtcNow()` (Polish local date `Europe/Warsaw`).
  8. Persist `Invoice` + `InvoiceLines` atomically via EF Core `IUnitOfWork`.
- **Error Handling (`Result<T>`):**
  - `Invoice.EmptyFile` (400 Bad Request)
  - `Invoice.InvalidXmlSyntax` / `Invoice.UnsupportedSchema` (422 Unprocessable Entity)
  - `Invoice.SecurityViolation` (400 Bad Request — DTD/XXE attempt detected)
  - `Invoice.DuplicateInvoice` (409 Conflict for single API upload; counted as skipped in batch upload)
  - `Storage.UploadFailed` (503 Service Unavailable — no DB commit occurs if blob storage fails).

#### `UC-02`: Scheduled KSeF API 2.0 Sync
- **Trigger:** Hangfire recurring job (`KsefSyncJob`, default cron every 15 minutes) or manual trigger `POST /api/v1/ksef/sync`.
- **Preconditions:** `Ksef:Mode` configured (`Http` for KSeF 2.0 Test API `https://api-test.ksef.mf.gov.pl/api/v2` with Type 1 KSeF certificate / self-signed test certificate, or `Local` / Demo mode without certificate).
- **Main Flow (KSeF API 2.0):**
  1. Resolve `sinceUtc` from last successful `KsefSyncLog.CompletedAtUtc` minus a **5-minute overlap buffer** (`lastCompletedUtc.AddMinutes(-5)`) to guarantee zero missed invoices accepted around boundary timestamps (or `Now - 30 days` on first run).
  2. Authenticate via KSeF 2.0 challenge-response flow: `POST /auth/challenge` -> sign challenge XML with **XAdES** using configured Type 1 certificate -> obtain JWT `accessToken` + `refreshToken` (cached and refreshed transparently prior to expiry).
  3. Query incoming purchase invoice metadata (`SubjectType = "Subject2"`, `DateType = "Invoicing"`, i.e., KSeF acceptance timestamp) via `POST /invoices/query/metadata` and fetch XML payloads via `GET /invoices/ksef/{ksefNumber}`, protected by Polly retry + circuit breaker (`Microsoft.Extensions.Http.Resilience`).
  4. For each fetched XML document + `KsefNumber`, run the same idempotent ingestion pipeline as `UC-01` (`IngestionSource = KsefApi`).
  5. Record `KsefSyncLog` with `FetchedCount`, `ImportedCount`, `SkippedDuplicateCount`, `Status` (`Succeeded` / `PartiallyFailed` / `Failed`), and optional `ErrorMessage`.
- **Local / Demo Mode:** When `Ksef:Mode == "Local"` or no signing certificate is configured, `LocalKsefClient` operates safely without external certificates so Demo Mode (`UC-10`) and manual XML uploads remain 100% functional.
- **Error Handling (`Result<T>`):** Transient HTTP 429/5xx failures are retried with exponential backoff + jitter; persistent failures log a `Failed` `KsefSyncLog` entry without crashing Hangfire worker threads once circuit opens.

#### `UC-03`: Automatic Cost Categorization on Import
- **Trigger:** Executed automatically inside `UC-01` and `UC-02` before saving an `Invoice`.
- **Main Flow:** Evaluates categorization strategies in strict priority order:
  1. `SupplierNip` rule match
  2. `ProductKeyword` rule match weighted across `FaWiersz` lines
  3. Fallback to system category `Do przypisania` (`UNASSIGNED`).
- **Details:** See Section 5.2.

#### `UC-04`: Manual Category Assignment & Rule Management
- **Trigger:** Manager changes an invoice's category in UI/API (`PATCH /api/v1/invoices/{id}/category`) or creates/edits/deactivates a categorization rule (`/Rules` or `/api/v1/categorization-rules`).
- **Main Flow (Category Assignment):**
  1. Verify target `CostCategory` exists.
  2. Update `Invoice.CategoryId` and set `CategorizationSource = ManualOverride`.
  3. Optionally (if user checks "Zapisz regułę dla tego dostawcy"), create/update an active `SupplierNip` rule for `Invoice.SupplierNip`.
- **Invariant:** Automated re-categorization jobs NEVER overwrite an invoice whose `CategorizationSource == ManualOverride`.

#### `UC-05`: Payment Lifecycle Management
- **Trigger:**
  - Manager clicks **"Oznacz jako opłaconą"** (`POST /api/v1/invoices/{id}/pay`) for full one-click payment.
  - Manager records partial payment (`POST /api/v1/invoices/{id}/payments` with `Amount`).
  - Daily Hangfire sweep (`OverdueInvoicesJob` at 00:05 UTC / 01:05 CET) marks unpaid/partially paid invoices past `DueDate` as `Overdue`.
- **Main Flow:** Domain aggregate enforces non-negative monetary amounts, prevents overpayment beyond `TotalGross` (returns `Result.Failure(InvoiceErrors.PaymentExceedsTotalGross)`), updates `PaidAmount`, `PaidAtUtc`, and recomputes `PaymentStatus`.

#### `UC-06`: Upcoming Liabilities Forecast (7 & 14 Days)
- **Trigger:** Dashboard load or `GET /api/v1/liabilities/upcoming?days=7` / `days=14`.
- **Main Flow:** Returns invoices where `PaymentStatus IN ('Unpaid', 'PartiallyPaid', 'Overdue')` grouped into:
  - **Overdue (`Przeterminowane`):** `DueDate < Today`
  - **Due in 7 days (`Najbliższe 7 dni`):** `DueDate BETWEEN Today AND Today + 7 days`
  - **Due in 14 days (`Najbliższe 14 dni`):** `DueDate BETWEEN Today AND Today + 14 days`
  - Remaining balance calculated strictly as `TotalGross - PaidAmount`.

#### `UC-07`: GoPOS Sales CSV Import
- **Trigger:** Manager uploads GoPOS `.csv` report via UI (`/Uploads`) or `POST /api/v1/sales/upload-csv` (optionally passing custom column names).
- **Main Flow:**
  1. Compute `CsvSha256Hash` of raw bytes. If exact file was already imported (`dbo.SalesImportBatches`), return `Sales.DuplicateCsvFile` conflict (`Result.Failure`).
  2. Detect encoding (UTF-8 without/with BOM checked strictly first; fallback to `Windows-1250` via `CodePagesEncodingProvider.Instance`).
  3. Detect delimiter (`,` typical of real GoPOS 10-column exports, or `;`) by inspecting header line outside quotes.
  4. Parse rows with `CsvHelper` using flexible case-insensitive column mapping, multi-format Polish dates (`d.MM.yyyy`, `dd.MM.yyyy`, `yyyy-MM-dd`), `decimal(10,3)` quantities (`"0,5"`, `"1,25"`), quoted Polish comma decimals & integers (`"21,14"`, `"26"`), negative profit (`"-12,22"`), `DiscountAmount` (`Wartość zniżek`), and `TheoreticalCost` (`Koszt`).
  5. Normalize product names (`Trim()`, collapse multiple spaces, strip trailing periods e.g. `"Karafka wody."` -> `"Karafka wody"`).
  6. Resolve `SalesCategory` (`Kitchen`, `Bar`, `Packaging`, `Excluded`, or `Unmapped`) prioritizing an optional `Kategoria` CSV column if present, otherwise matching against `dbo.SalesProductRules` (`ExactNormalizedName` -> `KeywordContains`).
  7. Upload raw CSV to Azurite container `raw-sales-reports`.
  8. Persist `SalesImportBatch` and upsert `dbo.SalesRecords` keyed by `(SaleDate, ReceiptNumber, NormalizedProductName)` so re-exported overlapping date ranges update rather than double-count sales.

#### `UC-08`: Cost Structure & Food/Beverage Cost % Analytics
- **Trigger:** Dashboard load or `GET /api/v1/analytics/cost-summary`, `GET /api/v1/analytics/food-cost` with `dateFrom` and `dateTo`.
- **Default Analytical Window:** Rolling **30 days** (`today.AddDays(-29)..today`) — with quick presets (`30 dni`, `Bieżący miesiąc`, `Poprzedni miesiąc`, `90 dni`) — so sporadic bulk stock deliveries do not distort single-day KPI ratios.
- **Main Flow:** Dapper executes parameterized T-SQL queries returning:
  - Total net/vat/gross cost per category + percentage share of total costs (`SUM(TotalNet) OVER ()`).
  - `FoodCostPercent` (`Kuchnia` net cost / `Kitchen` net sales × 100) and `BeverageCostPercent` (`Bar` net cost / `Bar` net sales × 100), strictly excluding `Excluded` (tips/`Napiwek`) and `Packaging` from Food/Beverage sales denominators.
  - `TotalDiscountAmount` (`Suma rabatów` from GoPOS) and `TotalTheoreticalPosCost` (POS recipe cost) vs real KSeF Kitchen+Bar net costs, plus monthly time-series data for Chart.js.

#### `UC-09`: Supplier Price Drift Detection (>5%)
- **Trigger:** Dashboard alert widget, `/Analytics/PriceAlerts`, or `GET /api/v1/analytics/price-alerts`.
- **Main Flow:** Dapper executes T-SQL `LAG()` window query partitioned by `(SupplierNip, NormalizedProductName, UnitOfMeasure)` ordered by `(IssueDate, ImportedAtUtc, LineNumber)`. Returns all occurrences within the requested date window where unit net price increased by strictly `> 5.00%` (threshold configurable, default `5.0m`) compared to the immediately preceding invoice line from the same supplier.

#### `UC-10`: Demo Mode Seeding
- **Trigger:** Application startup when `DemoMode:Enabled == true` (default in `appsettings.Development.json` and Docker Compose demo profile) and `dbo.Invoices` is empty.
- **Main Flow:** Programmatically generates 3 months of valid synthetic **KSeF FA(2) & FA(3) XML documents** and a synthetic **GoPOS CSV sales report**, then feeds them through the real parsers/importers and Azurite storage pipeline so the dashboard immediately exhibits:
  - Realistic Polish HoReCa expenses across all categories (including an unmapped supplier handled by keyword rules),
  - Intentional >5% price hikes across 4 key ingredients/beverages,
  - Overdue, partially paid, paid, and upcoming (7d/14d) invoices,
  - 90 days of daily Kitchen and Bar sales producing realistic Food Cost (~29–34%) and Beverage Cost (~22–27%) trends.

---

## 3. KSeF XML Schema Mapping (`FA(2)` & `FA(3)`)

### Supported Namespaces & XML Security
The parser uses `System.Xml.Linq` (`XDocument`) backed by a hardened `XmlReaderSettings` configuration:
- `DtdProcessing = DtdProcessing.Prohibit`
- `XmlResolver = null`
- `MaxCharactersFromEntities = 1024`

Element traversal matches **`XElement.Name.LocalName`** rather than hardcoding a single XML namespace, allowing seamless support for both official Polish Ministry of Finance schemas:
- **FA(2):** `http://crd.gov.pl/wzor/2023/06/29/12648/` (`KodFormularza/@kodSystemowy = "FA (2)"`)
- **FA(3):** `http://crd.gov.pl/wzor/2025/06/25/13775/` (`KodFormularza/@kodSystemowy = "FA (3)"`)

### Header & Payment Field Mapping

| KSeF XML XPath (LocalName-matched) | Domain / DTO Property | Type | Required | Fallback / Normalization Rules |
| :--- | :--- | :--- | :--- | :--- |
| `Faktura/Naglowek/KodFormularza/@kodSystemowy` | `SchemaVersion` | `string` | Yes | Accepts `"FA (2)"` or `"FA (3)"`; defaults to `"FA (2)"` if namespace matches FA(2). |
| `Faktura/Naglowek/NumerKSeF` (or KSeF API envelope metadata) | `KsefNumber` | `string?` | No | Trimmed, max 64 chars (e.g., `9990000014-20261015-ABCDEF123456-01`). Null for offline/pre-KSeF XML uploads. |
| *(Computed from raw XML stream)* | `XmlSha256Hash` | `string` | Yes | Lowercase 64-character hex SHA-256 digest. |
| `Faktura/Podmiot1/DaneIdentyfikacyjne/NIP` | `SupplierNip` | `Nip` | Yes | Normalized 10-digit Polish NIP validated with mod-11 checksum. |
| `Faktura/Podmiot1/DaneIdentyfikacyjne/Nazwa` | `SupplierName` | `string` | Yes | Trimmed; max 256 chars. Fallback `Podmiot1/DaneIdentyfikacyjne/PelnaNazwa` if legacy. |
| `Faktura/Podmiot2/DaneIdentyfikacyjne/NIP` | `BuyerNip` | `Nip?` | No | Validated if present; ignored (`null`) if `BrakID = 1` or absent. |
| `Faktura/Fa/KodWaluty` | `Currency` | `string` | Yes | ISO-4217 uppercase 3-letter code; defaults to `"PLN"` if missing. |
| `Faktura/Fa/P_1` | `IssueDate` | `DateOnly` | Yes | ISO `yyyy-MM-dd` format. |
| `Faktura/Fa/P_2` | `InvoiceNumber` | `InvoiceNumber` | Yes | Trimmed, non-empty, max 128 chars. |
| `Faktura/Fa/P_6` or `Faktura/Fa/OkresFa/P_6_Do` | `SaleDate` | `DateOnly?` | No | ISO `yyyy-MM-dd` if present. |
| `Faktura/Fa/Platnosc/TerminPlatnosci/Termin` | `DueDate` | `DateOnly` | Derived | Order of precedence:<br>1. First valid `TerminPlatnosci/Termin` (`yyyy-MM-dd`)<br>2. Parse integer days from `TerminPlatnosci/TerminOpis` (e.g., `"14 dni"`) -> `IssueDate.AddDays(days)`<br>3. If `Platnosc/Zaplacono == "1"`, use `Platnosc/DataZaplaty` or `IssueDate`<br>4. Fallback: `IssueDate.AddDays(14)` with `IsDueDateEstimated = true`. |
| `Faktura/Fa/Platnosc/Zaplacono` | `IsInitiallyPaid` | `bool` | No | `"1"` or `"true"` -> marks invoice `Paid` (`PaidAmount = TotalGross`) on import. |
| `Faktura/Fa/P_13_1` .. `P_13_7` | `TotalNet` | `Money` | Yes | Sum of populated `P_13_1`..`P_13_7` net buckets (`InvariantCulture` decimal). If none present, sum `FaWiersz/P_11`. |
| `Faktura/Fa/P_14_1` .. `P_14_5` | `TotalVat` | `Money` | Yes | Sum of populated `P_14_1`..`P_14_5` VAT buckets. Fallback: `TotalGross - TotalNet`. |
| `Faktura/Fa/P_15` | `TotalGross` | `Money` | Yes | Gross total payable amount (`decimal(18,2)`). |

### Line Item Mapping (`Faktura/Fa/FaWiersz`)

| KSeF XML Element | Property | Type | Required | Fallback / Calculation Rules |
| :--- | :--- | :--- | :--- | :--- |
| `NrWierszaFa` | `LineNumber` | `int` | Yes | Parsed positive integer; fallback sequential 1-based index if omitted. |
| `P_7` | `ProductName` | `string` | Yes | Trimmed, max 512 chars. |
| *(Derived from `P_7`)* | `NormalizedProductName` | `string` | Yes | Trimmed, consecutive whitespace collapsed to single space, converted via `ToUpperInvariant()` for deterministic `LAG()` matching across invoices. |
| `P_8A` | `UnitOfMeasure` | `string` | Yes | Trimmed, normalized lowercase (`"kg"`, `"l"`, `"szt."`, `"op."`), max 32 chars; defaults to `"szt."`. |
| `P_8B` | `Quantity` | `decimal(18,4)` | Yes | Must be `> 0` for standard purchase lines (defaults to `1m` if omitted on service lines). |
| `P_9A` | `UnitNetPrice` | `decimal(18,4)` | Yes | Unit net price. If `P_9A` is absent and `P_9B` (unit gross) is present, compute `ROUND(P_9B / (1 + vatRate), 4)`. If both absent, compute `ROUND(NetAmount / Quantity, 4)`. |
| `P_11` | `NetAmount` | `decimal(18,2)` | Yes | Line net amount. If omitted and `P_11A` (gross) is present, compute `ROUND(P_11A / (1 + vatRate), 2)`. |
| `P_12` | `VatRateCode` | `string` | Yes | Accepts `"23"`, `"22"`, `"8"`, `"7"`, `"5"`, `"0"`, `"zw"`, `"np"`, `"oo"`. |
| *(Derived)* | `VatAmount` | `decimal(18,2)` | Yes | `ROUND(NetAmount * NumericVatRate, 2)` (`0` for `"0"`, `"zw"`, `"np"`, `"oo"`). |
| *(Derived)* | `GrossAmount` | `decimal(18,2)` | Yes | `P_11A` if explicitly supplied, otherwise `NetAmount + VatAmount`. |

> **FA(2) vs FA(3) Compatibility Note:** `FA(3)` preserves the core `Podmiot1`, `Podmiot2`, `Fa`, `P_1`, `P_2`, `P_6`, `P_13_*`, `P_14_*`, `P_15`, `Platnosc`, and `FaWiersz` (`NrWierszaFa`, `P_7`, `P_8A`, `P_8B`, `P_9A`, `P_11`, `P_12`) semantics used by Profitics, while adding optional fields (e.g., `TerminPlatnosci/TerminOpis` and enhanced payment flags). Matching on `LocalName` and validating `@kodSystemowy` against `FA (2)` / `FA (3)` ensures full dual-schema compatibility without duplicating parser code.

---

## 4. GoPOS CSV Format & Mapping Rules

### Real GoPOS Product Sales Export Format (10 Columns)
Real GoPOS product sales exports are **UTF-8 (without BOM)**, comma-delimited (`,`), with quoted values containing Polish comma decimals (or unpadded integers like `"26"`), **no `Kategoria` column**, and single-digit day formats (`"3.09.2026"`):

```csv
Data utworzenia,Numer rachunku,Produkt,"Ilość sprzedanych","Wartość sprzedaży","Wartość sprzedaży netto","Wartość zniżek","Wartość bez zniżek","Zysk","Koszt"
"27.08.2026","00132","Kawa z mlekiem","2","26","21,14","0,00","26","18,02","3,12"
"3.09.2026","001114","Karafka wody.","0,5","8","6,50","0,00","8","6,50","0,00"
"28.08.2026","00137","Danie obiadowe","2","0,00","0,00","66","66","-12,22","12,22"
"29.11.2026","0011189","Napiwek","1","9","9","0,00","9","9","0,00"
```

### Supported Edge Cases & Parsing Rules
- **Delimiters:** Auto-detected from header line outside quotes (`,` for real GoPOS product reports, `;` for legacy Excel/aggregated exports).
- **Character Encodings:** Strict UTF-8 (with or without BOM) checked first; falls back to **`Windows-1250`** on invalid UTF-8 sequences.
- **Dates:** Parsed via `DateOnly.TryParseExact` with `CultureInfo("pl-PL")` using format array: `["d.MM.yyyy", "dd.MM.yyyy", "yyyy-MM-dd", "d-MM-yyyy", "dd-MM-yyyy", "yyyy/MM/dd"]` — explicitly handling dates without leading zeros (`"3.09.2026"`).
- **Fractional Quantities:** `Quantity` (`Ilość sprzedanych`) is strictly **`decimal(10,3)`** (handles `"0,5"`, `"1,25"`, `"2"`). Never `int`.
- **Numbers, Discounts & Negative Profit:** Supports quoted/unquoted Polish comma decimals (`"21,14"`), integers without decimal suffix (`"26"`, `"66"`), and signed negative profit (`"-12,22"` when 100% discount makes `NetSales = 0.00` while `TheoreticalCost > 0`).
- **Product Name Normalization (`ProductNameNormalizer.Normalize`):**
  1. `Trim()` leading/trailing whitespace,
  2. Collapse consecutive internal whitespace to a single space (`"b/a  piwo"` -> `"b/a piwo"`),
  3. Strip trailing periods (e.g. `"Karafka wody."` -> `"Karafka wody"`).
  *(Note: `SalesRecords.NormalizedProductName` preserves casing/clean display formatting or normalized uppercase comparison key; let `NormalizedProductName` be trimmed, collapsed whitespace, trailing dots stripped, case-folded via `ToUpperInvariant()` for deterministic uniqueness, while storing cleaned `ProductName` for UI display.)*
- **Natural Idempotency Key:** `(SaleDate, ReceiptNumber, NormalizedProductName)`. If an optional summary CSV omits `Numer rachunku`, fallback `ReceiptNumber = "SUMMARY"`. Within the same CSV batch, if two rows normalize to the same `(SaleDate, ReceiptNumber, NormalizedProductName)`, monetary & quantity columns are summed before upsert.

### Flexible Column Mapping
The importer supports user-provided `GoPosColumnMapping` overrides as well as automatic case-insensitive header resolution:

| Target Field | Default Recognized Header Aliases | Required |
| :--- | :--- | :--- |
| `SaleDate` | `Data utworzenia`, `Data`, `Data sprzedaży`, `Dzień`, `Date`, `SaleDate` | Yes |
| `ReceiptNumber` | `Numer rachunku`, `Nr rachunku`, `Rachunek`, `ReceiptNumber` | No (defaults to `"SUMMARY"`) |
| `ProductName` | `Produkt`, `Nazwa produktu`, `Pozycja`, `Product`, `ProductName` | Yes (unless `SalesCategory` column acts as group) |
| `Quantity` | `Ilość sprzedanych`, `Ilosc sprzedanych`, `Ilość`, `Ilosc`, `Quantity` | No (defaults to `1m`) |
| `GrossSales` | `Wartość sprzedaży`, `Wartosc sprzedazy`, `Sprzedaż brutto`, `Brutto`, `GrossSales` | No (defaults to `NetSales`) |
| `NetSales` | `Wartość sprzedaży netto`, `Wartosc sprzedazy netto`, `Sprzedaż netto`, `Netto`, `NetSales` | Yes |
| `DiscountAmount` | `Wartość zniżek`, `Wartosc znizek`, `Zniżki`, `Rabaty`, `DiscountAmount` | No (defaults to `0m`) |
| `GrossWithoutDiscount` | `Wartość bez zniżek`, `Wartosc bez znizek`, `GrossWithoutDiscount` | No (defaults to `GrossSales + DiscountAmount`) |
| `PosProfit` | `Zysk`, `Profit`, `PosProfit` | No (defaults to `0m`) |
| `TheoreticalCost` | `Koszt`, `Koszt recepturowy`, `TheoreticalCost`, `Cost` | No (defaults to `0m`) |
| `SalesCategory` *(Optional)* | `Kategoria`, `Grupa`, `Grupa sprzedażowa`, `SalesGroup`, `Category` | No (if present, overrides rule resolution!) |

### Sales Category Mapping (`SalesCategory` Enum)
Because real GoPOS product exports lack a `Kategoria` column, every row is classified into `SalesCategory`:
1. **`Kitchen` (`1`)** — Kitchen food items (included in Food Cost % denominator).
2. **`Bar` (`2`)** — Bar beverages, coffee, alcohol (included in Beverage Cost % denominator).
3. **`Packaging` (`3`)** — Takeaway packaging (`Opakowanie na wynos`, etc. — excluded from Food/Beverage Cost %).
4. **`Excluded` (`4`)** — Tips (`Napiwek`, `Tip`, `Serwis` — strictly excluded from Food/Beverage Cost % denominators so 0% VAT tips never artificially deflate cost ratios!).
5. **`Unmapped` (`0`)** — Unrecognized product awaiting manual or keyword rule assignment in `/Rules`.

**Resolution Order:**
1. Optional `Kategoria` CSV column if present and non-empty (`Kuchnia`/`Food` -> `Kitchen`, `Bar`/`Napoje` -> `Bar`, `Opakowania` -> `Packaging`, `Wykluczone`/`Napiwek` -> `Excluded`).
2. Active `SalesProductRule` with `MatchType == ExactNormalizedName` (manual per-product override).
3. Active `SalesProductRule` with `MatchType == KeywordContains` ordered by `Priority ASC`.
4. Fallback -> `SalesCategory.Unmapped`.

---

## 5. Domain Rules & Mathematical Formulas

### 5.1 Value Objects & Polish `Nip` Checksum Validation

1. **`Nip` (Value Object):**
   - Normalization: strip `"PL"` prefix (case-insensitive), whitespace, and hyphens (`-`).
   - Format check: must consist of exactly **10 ASCII digits** (`^\d{10}$`).
   - Polish Ministry of Finance Modulo-11 Checksum:
     - Weights: $W = [6, 5, 7, 2, 3, 4, 5, 6, 7]$
     - Sum: $S = \sum_{i=0}^{8} d_i \cdot W_i$
     - Control digit: $C = S \bmod 11$
     - Valid iff $C \neq 10$ **and** $C = d_9$.
   - **Test & Demo Policy:** Real production/taxpayer NIPs are strictly forbidden in code, tests, and seeders. All synthetic NIPs use the unassigned prefix `999`:

   | Synthetic NIP | Checksum Verification ($S \bmod 11$) | Demo Entity Name |
   | :--- | :--- | :--- |
   | `9990000014` | $162 + 1\cdot 7 = 169 \equiv 4 \pmod{11}$ (Valid) | `GastroHurt Sp. z o.o. - DEMO` (`Kuchnia`) |
   | `9990000020` | $162 + 2\cdot 7 = 176 \equiv 0 \pmod{11}$ (Valid) | `Browar i Alkohole Polskie S.A. - DEMO` (`Bar`) |
   | `9990000037` | $162 + 3\cdot 7 = 183 \equiv 7 \pmod{11}$ (Valid) | `EkoEnergia Dystrybucja Sp. z o.o. - DEMO` (`Media`) |
   | `9990000043` | $162 + 4\cdot 7 = 190 \equiv 3 \pmod{11}$ (Valid) | `Kamienica Rynek Nieruchomości Sp. z o.o. - DEMO` (`Czynsz i stałe`) |
   | `9990000050` | $162 + 5\cdot 7 = 197 \equiv 10 \pmod{11}$ (**Invalid mod-11=10 test vector**) | *(Used strictly for negative unit tests)* |
   | `9990000066` | $162 + 6\cdot 7 = 204 \equiv 6 \pmod{11}$ (Valid) | `CzystyLokal Opakowania i Chemia Sp. j. - DEMO` (`Chemia i opakowania`) |
   | `9990000072` | $162 + 7\cdot 7 = 211 \equiv 2 \pmod{11}$ (Valid) | `Hurtownia Wielobranżowa MakroMix - DEMO` *(Intentionally without NIP rule to test keyword fallback)* |
   | `9990000089` | $162 + 8\cdot 7 = 218 \equiv 9 \pmod{11}$ (Valid) | `Bistro Pod Złotą Choinką Sp. z o.o. - DEMO` *(Demo Buyer `Podmiot2`)* |

2. **`Money` (Value Object):**
   - Stores `Amount` (`decimal`, rounded using `MidpointRounding.AwayFromZero` to 2 decimal places) and `Currency` (3-letter uppercase ISO code, default `"PLN"`).
   - Arithmetic operators (`Add`, `Subtract`) require identical currencies and return `Result<Money>` on currency mismatch rather than throwing exceptions.

3. **`InvoiceNumber` (Value Object):**
   - Trimmed non-empty string, max 128 characters.

---

### 5.2 Cost Categories & Categorization Engine (Strategy / Chain of Responsibility)

#### System Seeded Categories (`dbo.CostCategories`)
| `Code` | Polish UI Display Name | `SalesGroupCorrelation` | `DisplayOrder` |
| :--- | :--- | :--- | :---: |
| `KITCHEN` | `Kuchnia` | `Kitchen` (`1`) | 1 |
| `BAR` | `Bar` | `Bar` (`2`) | 2 |
| `UTILITIES` | `Media` | `None` (`0`) | 3 |
| `RENT_FIXED` | `Czynsz i stałe` | `None` (`0`) | 4 |
| `CHEMICALS_PACKAGING` | `Chemia i opakowania` | `None` (`0`) | 5 |
| `OTHER` | `Inne` | `None` (`0`) | 6 |
| `UNASSIGNED` | `Do przypisania` | `None` (`0`) | 99 |

#### Categorization Resolution Chain
Strategies execute in strict order; the first strategy that produces a match terminates the chain:
1. **`SupplierNipCategorizationStrategy` (`Priority 1`):**
   - Queries active rules with `RuleType == SupplierNip` ordered by `Priority ASC`.
   - Matches normalized 10-digit `Pattern == Invoice.SupplierNip.Value`.
   - On match: assigns `TargetCategoryId` with `CategorizationSource.SupplierNipRule`.
2. **`ProductKeywordCategorizationStrategy` (`Priority 2`):**
   - Evaluates active rules with `RuleType == ProductKeyword` ordered by `Priority ASC`.
   - Iterates through every `InvoiceLine` on the invoice:
     - Finds the first active keyword rule (lowest `Priority`) where `line.ProductName` contains `rule.Pattern` (`StringComparison.OrdinalIgnoreCase`).
     - Accumulates `line.NetAmount` (weighted by monetary value; uses `1.00m` if `NetAmount <= 0`) into a score bucket for `rule.TargetCategoryId`.
   - Selects the `TargetCategoryId` with the highest accumulated `NetAmount` score (tie-breaker: lowest `CostCategory.DisplayOrder`).
   - On match: assigns winning category with `CategorizationSource.KeywordRule`.
3. **`FallbackCategorizationStrategy` (`Priority 3`):**
   - Always succeeds and assigns the system category `Do przypisania` (`Code = "UNASSIGNED"`) with `CategorizationSource.FallbackUnassigned`.

---

### 5.3 Payment Status State Machine

Invoice payment state (`PaymentStatus`) is deterministically derived from `PaidAmount`, `TotalGross`, `DueDate`, and the current Polish local date (`today` from injected `TimeProvider`):

```text
if PaidAmount >= TotalGross:
    PaymentStatus = Paid
else if DueDate < today:
    PaymentStatus = Overdue
else if PaidAmount > 0:
    PaymentStatus = PartiallyPaid
else:
    PaymentStatus = Unpaid
```

**State Transition Rules:**
- `MarkAsPaid(utcNow)` sets `PaidAmount = TotalGross`, `PaidAtUtc = utcNow`, `PaymentStatus = Paid`.
- `RecordPartialPayment(amount, utcNow, today)`:
  - Rejects `amount <= 0` (`Payment.NonPositiveAmount`).
  - Rejects `PaidAmount + amount > TotalGross` (`Payment.ExceedsTotalGross`).
  - Updates `PaidAmount += amount`, sets `PaidAtUtc = utcNow` when reaching `TotalGross`, and re-evaluates `PaymentStatus`.
- `MarkOverdueIfExpired(today)` transitions `Unpaid` or `PartiallyPaid` invoices with `DueDate < today` to `Overdue`.

---

### 5.4 Food Cost %, Beverage Cost % & Price Drift Formulas

1. **Food Cost % & Beverage Cost % (with Tip/Packaging Exclusion & Discounts/POS Cost):**
   $$\text{Food Cost \%} = \operatorname{ROUND}\!\left(\frac{\sum \text{Net Cost}_{\text{Kuchnia}}}{\operatorname{NULLIF}\!\left(\sum \text{Net Sales}_{\text{SalesCategory=Kitchen}}, 0\right)} \times 100,\ 2\right)$$
   $$\text{Beverage Cost \%} = \operatorname{ROUND}\!\left(\frac{\sum \text{Net Cost}_{\text{Bar}}}{\operatorname{NULLIF}\!\left(\sum \text{Net Sales}_{\text{SalesCategory=Bar}}, 0\right)} \times 100,\ 2\right)$$
   - `SalesCategory.Excluded` (e.g., `Napiwek`) and `SalesCategory.Packaging` (`Opakowanie na wynos`) are strictly excluded from the denominators above.
   - Analytics also report `TotalDiscountAmount` (`SUM(DiscountAmount)`), `TotalTheoreticalPosCost` (`SUM(TheoreticalCost)`), and `CostVarianceAmount` (`(KitchenCostsNet + BarCostsNet) - TotalTheoreticalPosCost`) for real-vs-theoretical recipe cost comparison.
   - Default dashboard range: **rolling 30 days** (`today.AddDays(-29)..today`) so sporadic bulk deliveries do not skew daily Food Cost % figures.
   - If sales equal `0` for the selected range, percentage returns `NULL` (displayed as `Brak danych sprzedażowych` in UI instead of divide-by-zero).
   - **Benchmark Status Thresholds (UI visual indicator):**
     - `Optimal` (Green): `<= 30.00%`
     - `Warning` (Amber): `> 30.00%` and `<= 35.00%`
     - `Critical` (Red): `> 35.00%`

2. **Supplier Price Drift Alert (>5%):**
   - Partition key: `(SupplierNip, NormalizedProductName, UnitOfMeasure)`
   - Ordering key: `(IssueDate ASC, ImportedAtUtc ASC, LineNumber ASC)`
   - Previous unit net price: $P_{\text{prev}} = \operatorname{LAG}(\text{UnitNetPrice}) \text{ OVER (partition, order)}$
   - Drift calculation (only when $P_{\text{prev}} > 0$):
     $$\Delta\% = \operatorname{ROUND}\!\left(\frac{P_{\text{curr}} - P_{\text{prev}}}{P_{\text{prev}}} \times 100,\ 2\right)$$
   - **Alert Trigger:** $\Delta\% > \text{ThresholdPercent}$ (default `5.00m`). Note: strictly greater than `5.00%` (`5.00%` exact does not fire; `5.01%` fires).
   - **Important Temporal Rule:** The `LAG()` window must be computed over historical supplier invoice lines *before* applying the user's `@DateFrom` / `@DateTo` presentation filter so that a price hike occurring on the 1st of a month relative to an invoice from the previous month is always detected.

---

## 6. Localization & Security Standards

| Area | Standard |
| :--- | :--- |
| **Codebase Language** | 100% English (namespaces, classes, methods, DTOs, SQL identifiers, comments, XML docs, unit/integration tests, `README.md`, `docs/*.md`). |
| **User Interface & Demo Data** | 100% Polish in Razor views, validation messages displayed in UI, seeded category names, and fictional Polish HoReCa demo suppliers/products. |
| **Secrets & Credentials** | Never committed to git. Connection strings, SQL SA password, Azurite connection string, and KSeF test token are injected via environment variables / `.env` (with `.env.example` template committed). |
| **XML & File Security** | DTD processing strictly prohibited (`DtdProcessing.Prohibit`); upload file sizes capped (5 MB XML, 10 MB CSV); filenames sanitized before blob naming (blob paths use deterministic GUID/SHA-256 keys, never raw user filenames). |
| **Data Privacy** | Zero real Polish taxpayer NIPs, PESELs, IBANs, or actual company data anywhere in source control. |
