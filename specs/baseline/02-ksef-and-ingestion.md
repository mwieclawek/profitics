# Baseline 02 — KSeF Configuration, XML Ingestion & Sync Pipeline

- **Baseline Status:** Synchronized with code (`2026-12-07`) — *pre-Change 001*
- **Key Files:** `KsefConfiguration.cs`, `KsefSyncLog.cs`, `KsefHttpClient.cs`, `KsefAuthTokenProvider.cs`, `KsefAuthProtocolHelper.cs`, `KsefConnectionTester.cs`, `DynamicKsefClient.cs`, `LocalKsefClient.cs`, `KsefXmlParser.cs`, `KsefXadesSigner.cs`, `SyncKsefInvoicesCommandHandler.cs`, `UploadInvoiceXmlCommandHandler.cs`, `KsefSyncJob.cs`, `SettingsController.cs`, `UploadsController.cs`, `KsefApiController.cs`, `KsefSettingsApiController.cs`

---

## 1. KSeF Settings & Credential Management (`dbo.KsefConfigurations`)

- **Singleton entity (`Id = 1`):** `CompanyNip` (`Nip`), `Environment` (`Test = 1`, `Demo = 2`, `Production = 3`), `AuthMode` (`Token = 1`, `XadesCertificate = 2`), `EncryptedToken`, `TokenLast4`, `CertificateBlobPath` (container `ksef-certificates`), `EncryptedCertificatePassword`, `AutoSyncEnabled`, `SyncIntervalMinutes` (`5..1440`), `ConnectionStatus` (`NotConfigured = 0`, `Connected = 1`, `Error = 2`), `LastConnectionTestAtUtc`, `LastErrorMessage`, `UpdatedAtUtc`.
- **KSeF API 2.0 Base URLs (`KsefConfiguration.GetBaseUrl()`):**
  - `Test`: `https://api-test.ksef.mf.gov.pl/api/v2`
  - `Demo`: `https://api-demo.ksef.mf.gov.pl/api/v2`
  - `Production`: `https://api.ksef.mf.gov.pl/api/v2`
- **Connection Testing (`POST /Settings/Ksef/Test` & `POST /api/settings/ksef/test`):**
  - `KsefConnectionTester` calls `POST auth/challenge`, then either signs XAdES (`POST auth/xades-signature`) or encrypts token with public key (`GET security/public-key-certificates`, RSA-OAEP-SHA256 of `"{token}|{timestampMs}"`, `POST auth/ksef-token`), and transitions `ConnectionStatus` to `Connected` or `Error`.
- **UI & API Endpoints:**
  - MVC: `GET/POST /Settings/Ksef`, `POST /Settings/Ksef/Test`
  - REST API: `GET/PUT /api/settings/ksef` (accepts JSON or `multipart/form-data`), `POST /api/settings/ksef/test`

---

## 2. KSeF API 2.0 Client & Authentication

- **`KsefAuthTokenProvider`:** Thread-safe (`SemaphoreSlim(1,1)`) in-memory JWT cache with 60s refresh leeway (`POST auth/token/refresh`), configuration-fingerprint invalidation, and challenge-response fallback (`auth/challenge` -> `auth/xades-signature` or `auth/ksef-token` -> `auth/token/redeem` when `authenticationToken` is returned).
- **`KsefHttpClient` (`IKsefClient`):**
  - Queries `POST invoices/query/metadata` (and `?pageOffset={n}&pageSize=100` for subsequent pages) with:
    ```json
    {
      "subjectType": "Subject2",
      "dateRange": {
        "dateType": "Invoicing",
        "from": "<ISO-8601 UTC>",
        "to": "<ISO-8601 UTC>"
      }
    }
    ```
  - Parses `hasMore` and list arrays (`invoices`, `invoiceMetadataList`, `items`), reading `ksefNumber` and `invoicingDate` / `invoicingTimestamp` / `acquisitionTimestamp`.
  - Downloads each XML sequentially via `GET invoices/ksef/{ksefNumber}` (`Accept: application/xml`).
  - Configured with `AddStandardResilienceHandler()` (30s HTTP client timeout).
- **`DynamicKsefClient`:** Routes between `KsefHttpClient` and `LocalKsefClient` based on DB `KsefConfiguration` or fallback `KsefOptions`.

---

## 3. KSeF XML Parser (`FA(2)` & `FA(3)`) & Ingestion Pipeline

- **`KsefXmlParser`:** Hardened `XmlReaderSettings` (`DtdProcessing.Prohibit`, `XmlResolver = null`, `MaxCharactersFromEntities = 1024`, `MaxCharactersInDocument = 10_000_000`), max 5 MB, `LocalName` traversal supporting `FA (2)` (`http://crd.gov.pl/wzor/2023/06/29/12648/`) and `FA (3)` (`http://crd.gov.pl/wzor/2025/06/25/13775/`).
- **4-tier `DueDate` resolution:** `TerminPlatnosci/Termin` -> `TerminPlatnosci/TerminOpis` days -> `Zaplacono == 1` (`DataZaplaty` or `IssueDate`) -> `IssueDate + 14 days` (`IsDueDateEstimated = true`).
- **`UploadInvoiceXmlCommandHandler`:** Computes lowercase 64-char SHA-256 -> checks `ExistsByXmlHashAsync` -> parses XML -> checks `ExistsByKsefNumberAsync` -> uploads XML to `raw-invoices/{yyyy}/{MM}/{sha256}.xml` -> runs `ICategorizationEngine` -> creates `Invoice` + `InvoiceLine`s -> commits via `IUnitOfWork`.
- **Upload Surfaces:** `POST /Uploads/UploadXml`, `POST /api/v1/invoices/upload-xml` (single file `201`, multi-file `200`), `POST /Uploads/SyncKsef`, `POST /api/v1/ksef/sync`, `GET /api/v1/ksef/logs`.
- **`Uploads/Index.cshtml` Guard:** Disables `"Synchronizuj z KSeF"` button and shows warning banner linking to `/Settings/Ksef` when `ConnectionStatus == NotConfigured`.

---

## 4. Baseline Requirements (`REQ-KSEF-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-KSEF-01` | Store singleton KSeF settings (`CompanyNip`, `Environment`, `AuthMode`, encrypted token/cert password, auto-sync settings) and test connection. | `KsefConfiguration.cs`, `SaveKsefConfigurationCommandHandler.cs`, `TestKsefConnectionCommandHandler.cs` |
| `REQ-KSEF-02` | Hardened XXE-safe `FA(2)`/`FA(3)` XML parsing with 4-tier due date and line-price fallback calculations. | `KsefXmlParser.cs` |
| `REQ-KSEF-03` | Idempotent invoice ingestion by `XmlSha256Hash` and `KsefNumber` with immutable raw XML archival prior to DB commit. | `UploadInvoiceXmlCommandHandler.cs`, `InvoiceConfiguration.cs` |
| `REQ-KSEF-04` | KSeF API 2.0 challenge/XAdES/token authentication and `Subject2` / `Invoicing` invoice fetching. | `KsefAuthTokenProvider.cs`, `KsefAuthProtocolHelper.cs`, `KsefHttpClient.cs` |

---

## 5. Known Technical Debt / Audited Gaps *(Targeted by Change `001-ksef-backfill-and-polling`)*

1. **`AutoSyncEnabled` & `SyncIntervalMinutes` ignored:** `ProfiticsWebAppBuilder` schedules `KsefSyncJob` once at startup via `Ksef:SyncCron` (`*/15 * * * *`); `KsefSyncJob` and `SyncKsefInvoicesCommandHandler` never inspect `AutoSyncEnabled` or `SyncIntervalMinutes`.
2. **No KSeF acceptance cursor or 15-min overlap:** `SyncKsefInvoicesCommandHandler` uses local `KsefSyncLog.CompletedAtUtc` with a hardcoded 5-minute buffer (`OverlapMinutes` in `KsefOptions` is unused).
3. **No 30-day chunking, async queue, or checkpoints:** Large date ranges hit KSeF in a single synchronous HTTP request without chunking or resume support.
4. **No metadata-first batch deduplication:** `KsefHttpClient` downloads XML payloads for every metadata item before `UploadInvoiceXmlCommandHandler` checks `dbo.Invoices`.
5. **No per-invoice download error isolation:** A single `GET invoices/ksef/{ksefNumber}` failure aborts the entire sync fetch.
6. **No single-flight lock or HTTP `429 Retry-After` customization:** Concurrent manual + Hangfire syncs are not prevented across channels, and standard resilience does not explicitly honor `429 Retry-After` headers.
7. **`DynamicKsefClient` Token+Error quirk:** When `AuthMode == Token` and `ConnectionStatus == Error` (saved but not yet tested) and `Ksef:Mode != "Http"`, `DynamicKsefClient` falls back to `LocalKsefClient` instead of `KsefHttpClient`.
8. **`KsefConnectionTester` vs `KsefAuthTokenProvider` flag:** `KsefConnectionTester` passes `allowChallengeOnlyWhenTokenEndpointMissing: true`, whereas `KsefAuthTokenProvider` passes `false`.
