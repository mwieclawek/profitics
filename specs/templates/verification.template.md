# Verification Report: `<NNN-change-name>`

- **Change ID:** `<NNN-change-name>`
- **Verification Date:** `<YYYY-MM-DD>`
- **Verified By:** `<QA & SDD Compliance Agent>`
- **Overall Result:** `PENDING` <!-- PASSED | FAILED -->

---

## 1. Build & Test Execution Evidence

### 1.1 Solution Build
```powershell
dotnet build Profitics.sln -c Release
```
- **Exit Code:** `<0>`
- **Warnings / Errors:** `<verbatim summary>`

### 1.2 Automated Tests (Unit + Integration)
```powershell
$env:DOTNET_ROLL_FORWARD = "Major"
dotnet test Profitics.sln -c Release --no-build
```
- **Unit Tests (`Profitics.UnitTests`):** `<Passed / Failed / Skipped / Total>`
- **Integration Tests (`Profitics.IntegrationTests`):** `<Passed / Failed / Skipped / Total>`

### 1.3 Requirement Trait Filter Verification
```powershell
dotnet test Profitics.sln -c Release --no-build --filter "Requirement~REQ-<DOMAIN>-"
```
- **Result:** `<observed count passed>`

---

## 2. Requirement Traceability Matrix (`REQ -> Code -> Test`)

| Requirement ID | Implemented Code (`File:Symbol`) | Test Case (`Class.Method`) | xUnit `[Trait]` | Status |
| :--- | :--- | :--- | :--- | :--- |
| `REQ-...` | `<symbol>` | `<test method>` | `Requirement=REQ-...` | `PASS` |

---

## 3. Constitutional Compliance Checklist (`specs/CONSTITUTION.md`)

- [ ] `Profitics.Domain` & `Profitics.Application` compile with zero warnings (`TreatWarningsAsErrors`).
- [ ] Zero plaintext secrets in code, logs, or API responses; secrets protected via `ISecretProtector`.
- [ ] All state-changing MVC POST actions have `[ValidateAntiForgeryToken]`.
- [ ] Time-sensitive logic uses injected `TimeProvider`.
- [ ] EF Core migrations generated cleanly (no manual unmigrated schema drift).
- [ ] English codebase / Polish UI maintained.

---

## 4. Baseline Sync Checklist

- [ ] Updated affected `specs/baseline/*.md` file(s).
- [ ] Updated/accepted related ADR(s) in `specs/adr/` (if applicable).
- [ ] Marked `spec.md` and `tasks.md` as `DONE`.
