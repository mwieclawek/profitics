# Test Plan: `003-azure-free-tier-readiness`

- **Change ID:** `003-azure-free-tier-readiness`
- **Workflow:** `sdd-feature`
- **Specification:** [`specs/changes/003-azure-free-tier-readiness/spec.md`](spec.md)
- **Traceability Standard:** Every test carries `[Trait("Requirement", "REQ-AZURE-XX")]`.

---

## 1. Requirement Coverage Matrix (`REQ-AZURE-* -> Test`)

| Requirement ID | Test ID | Layer / Suite | Scenario & Assertion | Target Test File |
| :--- | :--- | :--- | :--- | :--- |
| `REQ-AZURE-01` | `IT-AZ-01` | Integration (WebApplicationFactory + MSSQL) | With `Hangfire:Enabled=false`, DI contains no `IRecurringJobManager`/`IBackgroundJobClient`, `/hangfire` returns `404`, and authenticated HTML page does not contain `href="/hangfire"`; with `Hangfire:Enabled=true`, link is present. | `tests/Profitics.IntegrationTests/Cloud/AzureReadinessIntegrationTests.cs` |
| `REQ-AZURE-01` | `UT-AZ-01` | Unit | `KsefSyncBackgroundWorker.ExecuteAsync` performs startup recovery once (`GetUnfinishedRunsAsync` called once) and awaits `Channel` without any periodic DB polling calls while idle. | `tests/Profitics.UnitTests/Cloud/AzureReadinessTests.cs` |
| `REQ-AZURE-02` | `IT-AZ-02` | Integration (WebApplicationFactory + MSSQL) | With `DataProtection:Storage=Database`, Host #1 encrypts a KSeF token via `ISecretProtector` persisting keys in `dbo.DataProtectionKeys`, and fresh Host #2 (disposed Host #1, empty temp filesystem) decrypts the exact plaintext token via `AppDbContext`. | `tests/Profitics.IntegrationTests/Cloud/AzureReadinessIntegrationTests.cs` |
| `REQ-AZURE-03` | `UT-AZ-02` | Unit | `SqlTransientRetryHelper.IsTransient` returns `true` for `40613`, `40197`, `40501`, `49918`, `-2` (including inner exceptions) and `false` for non-transient errors (`2627`, `18456`); `ExecuteAsync` retries transient failures and succeeds on attempt 3, while non-transient fails immediately on attempt 1. | `tests/Profitics.UnitTests/Cloud/AzureReadinessTests.cs` |
| `REQ-AZURE-03` | `IT-AZ-03` | Integration (MSSQL) | `ProfiticsWebAppBuilder` registers EF Core SQL Server `ExecutionStrategy` (`IsRetryingExecutionStrategy == true`). | `tests/Profitics.IntegrationTests/Cloud/AzureReadinessIntegrationTests.cs` |
| `REQ-AZURE-04` | `IT-AZ-04` | Integration (WebApplicationFactory + MSSQL) | `POST /api/cron/daily-sync`: returns `503` when `Cron:ApiKey` is empty; `401` when `X-Cron-Secret` missing/invalid; `409` when single-flight lock / active run exists; `200` skipping KSeF (`KsefSkipped=true`) + transitioning overdue invoices when unconfigured; `200` executing real KSeF sync + overdue transition when configured. | `tests/Profitics.IntegrationTests/Cloud/AzureReadinessIntegrationTests.cs` |
| `REQ-AZURE-04` | `UT-AZ-03` | Unit | Constant-time comparison in `CronSecretValidator` handles mismatched lengths, empty strings, and matching keys cleanly without throwing. | `tests/Profitics.UnitTests/Cloud/AzureReadinessTests.cs` |
| `REQ-AZURE-05` | `IT-AZ-05` | Integration (WebApplicationFactory) | With `DefaultConnection` pointing to an unreachable SQL port and `ForwardedHeaders:Enabled=true`, `GET /health` with `X-Forwarded-Proto: https` returns `200 Healthy` immediately without SQL access (`GET /health/ready` fails/reports `Unhealthy`). | `tests/Profitics.IntegrationTests/Cloud/AzureReadinessIntegrationTests.cs` |
| `REQ-AZURE-05` | `UT-AZ-04` | Unit | `Storage:Provider = "AzureBlob"` resolves `AzuriteBlobStorageService` cleanly in `AddKsefStorageModule`. | `tests/Profitics.UnitTests/Cloud/AzureReadinessTests.cs` |
| `REQ-AZURE-06` | `UT-AZ-05` | Structural / Build | Verify `infra/main.bicep`, `.github/workflows/deploy-azure.yml`, `.github/workflows/ksef-cron.yml`, and `docs/AZURE_DEPLOYMENT.md` syntax and required configuration parameters (`minReplicas: 0`, `maxReplicas: 1`, `autoPauseDelay: 15`, `useFreeLimit: true`, `X-Cron-Secret`, `300`). | `tests/Profitics.UnitTests/Cloud/AzureReadinessTests.cs` |

---

## 2. Verification Commands

```powershell
dotnet build Profitics.sln -c Release
$env:DOTNET_ROLL_FORWARD = "Major"
dotnet test Profitics.sln -c Release --no-build
dotnet test Profitics.sln -c Release --no-build --filter "Requirement~REQ-AZURE-"
```
