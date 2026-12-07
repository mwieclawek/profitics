# Baseline 03 — Categorization, Payments, Manual Expenses & Exports

- **Baseline Status:** Synchronized with code (`2026-12-07`)
- **Key Files:** `Invoice.cs`, `InvoiceLine.cs`, `CostCategory.cs`, `CategorizationRule.cs`, `CategorizationEngine.cs`, `AssignInvoiceCategoryCommandHandler.cs`, `CreateManualExpenseCommandHandler.cs`, `MarkInvoiceAsPaidCommandHandler.cs`, `RecordPartialPaymentCommandHandler.cs`, `RefreshOverdueInvoicesCommandHandler.cs`, `GetUpcomingLiabilitiesQueryHandler.cs`, `ExportInvoicesCsvQueryHandler.cs`, `GenerateInvoicePdfQueryHandler.cs`, `InvoiceCsvExporter.cs`, `InvoicePdfGenerator.cs`, `OverdueInvoicesJob.cs`

---

## 1. Cost Categories & Categorization Engine

- **7 Seeded System Categories (`dbo.CostCategories`):**
  1. `KITCHEN` (`Kuchnia`, `SalesGroupCorrelation = Kitchen`)
  2. `BAR` (`Bar`, `SalesGroupCorrelation = Bar`)
  3. `UTILITIES` (`Media`, `None`)
  4. `RENT_FIXED` (`Czynsz i stałe`, `None`)
  5. `CHEMICALS_PACKAGING` (`Chemia i opakowania`, `None`)
  6. `OTHER` (`Inne`, `None`)
  7. `UNASSIGNED` (`Do przypisania`, `None`, `DisplayOrder = 99`)
- **Strategy Priority Chain (`CategorizationEngine`):**
  1. `SupplierNipCategorizationStrategy` (active `SupplierNip` rule, ordered by `Priority ASC, CreatedAtUtc ASC`) -> `CategorizationSource.SupplierNipRule`
  2. `ProductKeywordCategorizationStrategy` (active `ProductKeyword` rules; first match per line accumulates `NetAmount > 0 ? NetAmount : 1.00m` per target category; winner by `Weight DESC, DisplayOrder ASC, CategoryId ASC`) -> `CategorizationSource.KeywordRule`
  3. `FallbackCategorizationStrategy` -> `UNASSIGNED` (`7`), `CategorizationSource.FallbackUnassigned`
- **Manual Override (`AssignInvoiceCategoryCommandHandler`):** Sets `CategorizationSource.ManualOverride`. When `CreateSupplierRule = true` and `SupplierNip` is present, creates a new active `SupplierNip` rule (priority 10) if none exists.
- **Rules Management UI & API:** `/Rules` (`RulesController`), `/api/v1/categorization-rules` (`GET`, `POST`, `PATCH /{id}/toggle`, `DELETE /{id}`), `GET /api/v1/categories`.

---

## 2. Payments, Liabilities & Overdue Lifecycle

- **State Machine (`Invoice.ComputePaymentStatus`):**
  - `PaidAmount >= TotalGross` -> `Paid`
  - `DueDate < todayLocalDate` -> `Overdue`
  - `PaidAmount > 0` -> `PartiallyPaid`
  - Otherwise -> `Unpaid`
- **Operations:**
  - Full 1-click payment (`MarkInvoiceAsPaidCommandHandler`): Idempotent on already-paid invoices (preserves original `PaidAtUtc`, updates `PaymentMethod` if provided).
  - Partial payment (`RecordPartialPaymentCommandHandler`): Rejects `<= 0` (`Payment.NonPositiveAmount`) and overpayment (`Payment.ExceedsTotalGross`).
  - Nightly Overdue Sweep (`OverdueInvoicesJob` @ `5 0 * * *` UTC, `[AutomaticRetry(Attempts = 3)]`): Transitions expired open invoices to `Overdue` using `PolishTimeHelper.GetToday(TimeProvider)`.
  - Upcoming Liabilities (`GetUpcomingLiabilitiesQueryHandler`, `/api/v1/liabilities/upcoming`): Buckets open invoices into `Overdue`, `DueWithin7Days`, and `DueWithin14Days`.

---

## 3. Manual Costs & Document Exports

- **Manual Expenses (`CreateManualExpenseCommandHandler`, `/Invoices/CreateManual`, `POST /api/v1/invoices/manual`):**
  - Persisted in `dbo.Invoices` with `IngestionSource.ManualExpense`, `CategorizationSource.ManualOverride`, nullable `XmlSha256Hash`, nullable `SupplierNip`, `PaymentMethod`, and optional `.pdf` / `.jpg` / `.jpeg` / `.png` attachment (<= 10 MB) stored in `manual-attachments`.
- **CSV Export (`InvoiceCsvExporter`, `GET /Invoices/ExportCsv`, `GET /api/v1/invoices/export-csv`):**
  - UTF-8 with BOM, `;` delimiter, `pl-PL` culture, 15 Polish header columns, up to `10,000` filtered rows.
- **PDF Export (`InvoicePdfGenerator`, `GET /Invoices/{id}/Pdf`, `GET /api/v1/invoices/{id}/pdf`):**
  - QuestPDF (`LicenseType.Community`) A4 Polish invoice summary.

---

## 4. Baseline Requirements (`REQ-CAT-*`, `REQ-PAY-*`, `REQ-EXP-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-CAT-01` | Deterministic 3-stage categorization chain (`SupplierNip` -> weighted `ProductKeyword` -> `UNASSIGNED`) and manual override preservation. | `CategorizationEngine.cs`, `AssignInvoiceCategoryCommandHandler.cs` |
| `REQ-PAY-01` | Payment state machine (`Unpaid`, `PartiallyPaid`, `Paid`, `Overdue`), overpayment prevention, `PaymentMethod` capture, and nightly overdue job. | `Invoice.cs`, `MarkInvoiceAsPaidCommandHandler.cs`, `RecordPartialPaymentCommandHandler.cs`, `OverdueInvoicesJob.cs` |
| `REQ-PAY-02` | Manual non-KSeF expense entry with optional attachment and automatic inclusion in cost/liability analytics. | `CreateManualExpenseCommandHandler.cs`, `Invoice.cs` |
| `REQ-EXP-01` | Filtered UTF-8 BOM CSV export and QuestPDF A4 Polish invoice summary PDF generation. | `InvoiceCsvExporter.cs`, `InvoicePdfGenerator.cs` |

---

## 5. Known Technical Debt / Audited Gaps

1. **`AssignInvoiceCategoryCommandHandler`** skips rule creation if an active `SupplierNip` rule already exists rather than updating its target category.
2. **`GetUpcomingLiabilitiesQueryHandler`** accepts `query.Days` (`?days=7`) but does not filter by it; always returns all 3 buckets.
3. **`ExportInvoicesCsvQueryHandler`** silently caps exports at `10,000` rows.
4. **`InvoicePdfGenerator.ComposeFooter`** calls `DateTime.UtcNow` directly instead of injected `TimeProvider`.
5. **`Invoice.Create` BuyerNip** silently ignores any invalid non-empty `rawBuyerNip` (falls back to `null` rather than failing validation).
