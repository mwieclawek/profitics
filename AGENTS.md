# AGENTS.md — Profitics SDD Governance

This file is the authoritative entry point for all AI coding agents operating in the **Profitics** repository.

---

## 1. Golden Rule: **No Spec, No Code**

**No agent may create, modify, or delete any file under `src/` or `tests/` (or alter build/runtime configuration) without an approved change package under `specs/changes/<NNN-name>/`.**

Every change to Profitics MUST follow the **Specification-Driven Development (SDD)** lifecycle below.

### Allowed vs. Restricted Paths Before Approval
- **Allowed during Specification & Planning (`Specify -> Plan -> Break down`):**
  - `AGENTS.md`, `.agent/**`, `specs/**`, `docs/**`, `README.md` (read-only analysis of `src/` and `tests/` is permitted).
- **Forbidden until `[HUMAN APPROVAL GATE]` is explicitly passed:**
  - `src/**`, `tests/**`, `Dockerfile`, `docker-compose*.yml`, `.env*`, `Directory.Build.props`, `Profitics.sln`.

---

## 2. Mandatory SDD Change Lifecycle

```text
1. Specify (specs/changes/<NNN-name>/spec.md)
   └─► 2. Plan (specs/changes/<NNN-name>/plan.md)
       └─► 3. Break down (tasks.md + test-plan.md)
           └─► [HUMAN APPROVAL GATE — HARD STOP]
               └─► 4. Implement (Orchestrated Waves)
                   └─► 5. Verify (dotnet build + dotnet test + verification.md)
                       └─► 6. Sync Baseline (specs/baseline/ + Status: DONE)
```

1. **Specify (`spec.md`):** Define the problem, scope, non-goals, functional & non-functional requirements with unique IDs (`REQ-<DOMAIN>-<NR>`), Given/When/Then acceptance criteria, edge cases, and open questions.
2. **Plan (`plan.md`):** Design Clean Architecture layer changes, EF Core migrations, Application ports/handlers, Infrastructure adapters/workers, Web API/MVC contracts, security boundaries, and risks in compliance with `specs/CONSTITUTION.md`.
3. **Break down (`tasks.md` + `test-plan.md`):** Decompose work into atomic tasks grouped into **disjoint implementation waves** with explicit file ownership, plus a 1:1 `REQ-* -> Test` matrix.
4. **`[HUMAN APPROVAL GATE]` (HARD STOP):** Stop and present the specification, plan, and open questions. Proceed to code edits **only** after explicit user approval (e.g., `"Zatwierdzam, ruszaj z Fazą 3"`).
5. **Implement (Orchestrated Waves):** Execute wave by wave using sub-agents with non-overlapping file paths. Never run `dotnet build` or `dotnet test` concurrently across parallel sub-agents.
6. **Verify (`verification.md`):** Run `dotnet build` and `dotnet test` (unit + integration), verify requirement filter execution, and populate `verification.md` with observed command results and the `REQ -> Code -> Test` matrix.
7. **Sync Baseline:** Update affected files in `specs/baseline/` (and add/update `specs/adr/` if an architectural decision changed) and set the change package status to `DONE`.

---

## 3. Traceability Standard (`REQ-<DOMAIN>-<NR>`)

Every requirement must be uniquely identified and traceable end-to-end:

| Artifact | Traceability Mechanism | Example |
| :--- | :--- | :--- |
| `spec.md` | Requirement table & Given/When/Then headings | `REQ-KSEF-SYNC-01` |
| `tasks.md` | Task row `Requirements` column | `T1.2 -> REQ-KSEF-SYNC-04` |
| `test-plan.md` | Coverage matrix row | `REQ-KSEF-SYNC-04 -> UT-KSEF-SYNC-04` |
| `tests/**/*.cs` | xUnit `[Trait]` attribute on test methods/classes | `[Trait("Requirement", "REQ-KSEF-SYNC-04")]` |
| `verification.md` | Final matrix `REQ -> Code -> Test -> Status` | `Verified (PASS)` |

Domain prefixes in use:
- `REQ-AUTH-*` (Authentication, users, Data Protection)
- `REQ-KSEF-*` / `REQ-KSEF-SYNC-*` (KSeF config, XML ingestion, backfill & polling)
- `REQ-CAT-*` (Cost categories & categorization engine)
- `REQ-INV-*` / `REQ-PAY-*` (Invoices, manual costs, payments, exports)
- `REQ-SALES-*` / `REQ-ANL-*` (GoPOS CSV & Dapper T-SQL analytics)
- `REQ-STOR-*` / `REQ-SEED-*` / `REQ-DESK-*` (Blob storage, seeding, Desktop & Docker)

---

## 4. Repository SDD Structure

- [`AGENTS.md`](AGENTS.md) — Root governance & agent operating manual.
- [`.agent/rules/sdd-governance.md`](.agent/rules/sdd-governance.md) — Enforceable SDD rules for AI agents.
- [`.agent/workflows/sdd-feature.md`](.agent/workflows/sdd-feature.md) — Repeatable workflow for new features.
- [`.agent/workflows/sdd-bugfix.md`](.agent/workflows/sdd-bugfix.md) — Repeatable workflow for bug fixes.
- [`specs/CONSTITUTION.md`](specs/CONSTITUTION.md) — Immutable engineering, architecture, security, DB, and language principles.
- [`specs/baseline/`](specs/baseline/) — Modular, code-synchronized system specifications (`00` through `05`).
- [`specs/adr/`](specs/adr/) — Architectural Decision Records (`0001+`).
- [`specs/templates/`](specs/templates/) — Canonical templates for `spec`, `plan`, `tasks`, `adr`, and `verification`.
- [`specs/changes/`](specs/changes/) — Numbered change packages (`<NNN-slug>/`).

---

## 5. Build, Migration & Verification Commands

- **Build (Release):**
  ```powershell
  dotnet build Profitics.sln -c Release
  ```
- **Run Unit + Integration Tests** (Docker Desktop required for `Testcontainers.MsSql`; set `DOTNET_ROLL_FORWARD=Major` on workstations with .NET 9/10 SDK only):
  ```powershell
  $env:DOTNET_ROLL_FORWARD = "Major"
  dotnet test Profitics.sln -c Release --no-build
  ```
- **Run Requirement-Filtered Tests:**
  ```powershell
  $env:DOTNET_ROLL_FORWARD = "Major"
  dotnet test Profitics.sln -c Release --no-build --filter "Requirement=REQ-KSEF-SYNC-01"
  ```
- **Add EF Core Migration:**
  ```powershell
  dotnet ef migrations add <MigrationName> --project src/Profitics.Infrastructure --startup-project src/Profitics.Web
  ```
