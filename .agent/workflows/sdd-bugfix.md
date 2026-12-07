# Workflow: SDD Bugfix (`sdd-bugfix`)

Use this streamlined SDD workflow for defects, regressions, security findings, or documented baseline drift remediations in **Profitics**.

---

## Phase A — Triage & Compact Specification (Read-Only on `src/` & `tests/`)

1. **Read Context:**
   - Read `AGENTS.md`, `specs/CONSTITUTION.md`, and the affected `specs/baseline/*.md` module.
2. **Allocate Change ID:**
   - Create `specs/changes/<NNN-fix-slug>/` (next 3-digit sequence number).
3. **Author Compact `spec.md`** (from `specs/templates/spec.template.md`):
   - Document reproduction steps, observed vs. expected behavior, and verified root cause (exact file paths and line numbers).
   - Define `REQ-<DOMAIN>-FIX-01..NN` (or reference the violated baseline `REQ-*`) with **Given / When / Then** regression criteria.
4. **Author Compact `plan.md`, `tasks.md`, and `test-plan.md`:**
   - Keep scope strictly minimal to the fix.
   - Include a mandatory regression test (Unit and/or Testcontainers Integration) tagged `[Trait("Requirement", "REQ-...")]` that reproduces the failure before the fix.

## Phase B — Human Approval Gate (HARD STOP)

5. Present the root cause, fix `spec.md` / `plan.md`, and regression test plan to the user.
6. **Do not modify `src/` or `tests/` until explicit user approval.**

## Phase C — Red-Green Fix & Verification

7. **Red:** Add the failing regression test with `[Trait("Requirement", "REQ-...")]` and confirm it fails against the unpatched code (or verify reproduction).
8. **Green:** Apply the minimal fix within constitutional boundaries.
9. **Verify:**
   - Run `dotnet build Profitics.sln -c Release`.
   - Run `DOTNET_ROLL_FORWARD=Major dotnet test Profitics.sln -c Release --no-build`.
   - Populate `specs/changes/<NNN-fix-slug>/verification.md` with observed command outputs and `REQ -> Code -> Test` evidence.

## Phase D — Baseline Sync & Closure

10. Update the affected `specs/baseline/*.md` file (including removing/resolving any listed entry in its *Known Technical Debt / Audited Gaps* section).
11. Mark `spec.md` as `Status: DONE`.
