# Baseline 04 — GoPOS Sales CSV & Dapper T-SQL Analytics

- **Baseline Status:** Synchronized with code (`2026-12-07`)
- **Key Files:** `GoPosCsvImporter.cs`, `SalesCategoryResolver.cs`, `ImportGoPosCsvCommandHandler.cs`, `UpsertSalesProductRuleCommandHandler.cs`, `SalesRepository.cs`, `AnalyticsReadRepository.cs`, `DapperSqlConnectionFactory.cs`, `SqlDateOnlyTypeHandler.cs`, `DashboardController.cs`, `PriceAlertsController.cs`, `AnalyticsApiController.cs`, `SalesApiController.cs`, `RulesApiController.cs`

---

## 1. GoPOS CSV Import & Sales Category Mapping

- **`GoPosCsvImporter`:**
  - Encoding: strict UTF-8 (with BOM stripping) falling back to `Windows-1250` (`CodePagesEncodingProvider.Instance`).
  - Delimiter auto-detection outside quotes on header line (`,` or `;`).
  - Flexible case-insensitive Polish/English header aliases + custom `GoPosColumnMapping` overrides.
  - Parses 8 date formats (`d.MM.yyyy`, `dd.MM.yyyy`, `yyyy-MM-dd`, `d-MM-yyyy`, `dd-MM-yyyy`, `yyyy/MM/dd`, `d.M.yyyy`, `d-M-yyyy`), Polish comma decimals, unpadded integers, `decimal(10,3)` quantities, negative profits, discounts, and theoretical POS cost.
  - Normalizes product names via `ProductNameNormalizer` and aggregates duplicate `(SaleDate, ReceiptNumber, NormalizedProductName)` rows within the same CSV batch.
- **`SalesCategoryResolver`:** Precedence: optional CSV `Kategoria` column (if not `Unmapped`) -> `SalesProductRule` `ExactNormalizedName` -> `KeywordContains` -> `SalesCategory.Unmapped`.
- **`ImportGoPosCsvCommandHandler`:** Enforces `CsvSha256Hash` batch deduplication -> parses CSV -> uploads raw file to `raw-sales-reports/{DateTo:yyyy}/{DateTo:MM}/{hash}.csv` -> upserts `dbo.SalesRecords` by `(SaleDate, ReceiptNumber, NormalizedProductName)`.
- **Sales Rules:** Creating/updating a `SalesProductRule` (`UpsertSalesProductRuleCommandHandler`) automatically recategorizes existing `Unmapped` `SalesRecords`.
- **Endpoints:** `POST /Uploads/UploadCsv`, `POST /api/v1/sales/upload-csv`, `GET /api/v1/sales/batches`, `GET /api/v1/sales/unmapped-products`, `GET/POST/DELETE /api/v1/sales-rules`.

---

## 2. Dapper T-SQL Analytics (`AnalyticsReadRepository`)

1. **`GetCostSummaryByCategoryAsync`:** Category cost totals + `SUM(TotalNet) OVER ()` share %, filtering `InvoiceCount > 0 OR CategoryCode <> 'UNASSIGNED'`.
2. **`GetFoodAndBeverageCostKpisAsync`:**
   - Correlates `Kuchnia` invoice net cost / `Kitchen` net sales and `Bar` invoice net cost / `Bar` net sales.
   - Strictly excludes `SalesCategory.Excluded` (e.g., `Napiwek`) and `SalesCategory.Packaging` from Food/Beverage denominators (`NULLIF(..., 0)` returns `NULL` when zero sales).
   - Computes `TotalDiscountAmount`, `TotalTheoreticalPosCost`, and `CostVarianceAmount`.
3. **`GetMonthlyCostTrendAsync`:** `FULL OUTER JOIN` of monthly costs and sales (`DashboardController` queries 4 months by default).
4. **`GetPriceDriftAlertsAsync`:**
   - Computes `LAG(UnitNetPrice)` partitioned by `(SupplierNip, NormalizedProductName, UnitOfMeasure)` ordered by `(IssueDate ASC, ImportedAtUtc ASC, LineNumber ASC)` **before** `@DateFrom`/`@DateTo` presentation filtering.
   - Excludes non-NIP manual expenses (`i.SupplierNip IS NOT NULL`) and zero-price lines (`il.UnitNetPrice > 0`).
   - Fires strictly when `PriceChangePercent > @ThresholdPercent` (default `5.00m`).
- **Endpoints:** `/`, `/PriceAlerts`, `GET /api/v1/analytics/cost-summary`, `GET /api/v1/analytics/food-cost`, `GET /api/v1/analytics/monthly-trend`, `GET /api/v1/analytics/price-alerts`.

---

## 3. Baseline Requirements (`REQ-SALES-*`, `REQ-ANL-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-SALES-01` | Import 10-column GoPOS CSV (UTF-8/Windows-1250, `,`/`;`, Polish dates/decimals) idempotently with `(SaleDate, ReceiptNumber, NormalizedProductName)` upsert. | `GoPosCsvImporter.cs`, `ImportGoPosCsvCommandHandler.cs`, `SalesRepository.cs` |
| `REQ-SALES-02` | Resolve `SalesCategory` (`Kitchen`, `Bar`, `Packaging`, `Excluded`, `Unmapped`) and recategorize unmapped records on rule upsert. | `SalesCategoryResolver.cs`, `UpsertSalesProductRuleCommandHandler.cs` |
| `REQ-ANL-01` | Dapper Food Cost % & Beverage Cost % excluding tips/packaging and safe against zero sales (`NULLIF`). | `AnalyticsReadRepository.cs` |
| `REQ-ANL-02` | Cross-month `LAG()` supplier price drift detection (`> 5.00%`) isolated by `(SupplierNip, NormalizedProductName, UnitOfMeasure)`. | `AnalyticsReadRepository.cs`, `GetPriceDriftAlertsQueryHandler.cs` |

---

## 4. Known Technical Debt / Audited Gaps

1. **`GoPosCsvImporter`** requires `ProductName` column unconditionally, even if an explicit `Kategoria` column is present.
2. **CSV upload size limit:** No 10 MB check exists in `ImportGoPosCsvCommandHandler`; HTTP controllers cap multipart requests at 15 MB.
3. **SQL cast precision:** `AnalyticsReadRepository` casts percentages as `DECIMAL(18,2)` (safe against overflow; older docs cited `DECIMAL(7,2)`).
