# Workflow: SDD New Feature (`sdd-feature`)

Use this workflow whenever implementing a new feature or architectural enhancement in **Profitics**.

---

## Phase A — Discover & Specify (Read-Only on `src/` & `tests/`)

1. **Read Governance & Baseline:**
   - Read `AGENTS.md`, `specs/CONSTITUTION.md`, the relevant `specs/baseline/*.md` module(s), and related `specs/adr/*.md`.
2. **Allocate Next Change ID:**
   - Inspect `specs/changes/` and pick the next 3-digit sequence number (e.g., `002-supplier-portal`).
   - Create `specs/changes/<NNN-slug>/`.
3. **Author `spec.md`** (from `specs/templates/spec.template.md`):
   - Set metadata `Status: DRAFT`.
   - Define problem statement, in-scope / out-of-scope boundaries, and requirements `REQ-<DOMAIN>-01..NN`.
   - Write concrete **Given / When / Then** acceptance criteria for every `REQ-*`, edge cases, error semantics (`Result<T>` / `ErrorType`), and any open questions.
4. **Author `plan.md`** (from `specs/templates/plan.template.md`):
   - Specify exact changes per Clean Architecture layer (`Domain`, `Application`, `Infrastructure`, `Web`, `Desktop`).
   - Include EF Core entity/configuration/migration details, Dapper T-SQL (if analytics touched), HTTP contracts, UI views, security controls, and risks.
   - If a significant architectural decision is introduced, draft a new ADR in `specs/adr/<NNNN-slug>.md` with `Status: Proposed`.
5. **Author `tasks.md` & `test-plan.md`** (from `specs/templates/tasks.template.md` and inline/separate test matrix):
   - Break work into sequential **Waves** (Wave 1: Domain & Persistence; Wave 2: Engine/Application/Infrastructure; Wave 3: Web UI/API; Wave 4: QA & SDD Compliance).
   - Ensure parallel sub-agents within any wave have **100% disjoint file ownership**.
   - Map every `REQ-*` to task IDs and to specific Unit + Integration test cases with `[Trait("Requirement", "REQ-...")]`.

## Phase B — Human Approval Gate (HARD STOP)

6. **Stop before editing any `.cs`, `.cshtml`, `.csproj`, or config file.**
7. Present to the user:
   - Summary of `spec.md`, `plan.md`, and `tasks.md`
   - Any open questions or trade-offs
   - Request explicit sign-off (`"Zatwierdzam..."`).

## Phase C — Orchestrated Implementation & Verification

8. Update `spec.md` metadata to `Status: APPROVED` -> `IN_PROGRESS`.
9. Execute waves sequentially according to `tasks.md`:
   - Enforce disjoint path ownership for any parallel sub-agents.
   - Run `dotnet build Profitics.sln -c Release` after Wave 1 (and after subsequent waves) — never concurrently across agents.
10. **Wave 4 (QA & Compliance):**
    - Implement all tests in `test-plan.md` with `[Trait("Requirement", "REQ-...")]`.
    - Run:
      ```powershell
      dotnet build Profitics.sln -c Release
      $env:DOTNET_ROLL_FORWARD = "Major"
      dotnet test Profitics.sln -c Release --no-build
      ```
    - Verify requirement traceability via `--filter "Requirement=REQ-..."`.
    - Complete `specs/changes/<NNN-slug>/verification.md` (using `specs/templates/verification.template.md`) with exact observed outputs and the `REQ -> Code -> Test` matrix.

## Phase D — Baseline Sync & Closure

11. Update affected `specs/baseline/*.md` documents to reflect the new implemented state.
12. Update any `Proposed` ADRs in `specs/adr/` to `Accepted`.
13. Mark `spec.md` (and `tasks.md`) as `Status: DONE`.
