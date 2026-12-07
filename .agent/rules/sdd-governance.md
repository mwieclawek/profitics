# SDD Governance Rules for AI Agents

These rules apply permanently to every AI coding agent working in the **Profitics** repository.

---

## Rule 1: No Spec, No Code (Hard Gate)

1. You MUST NOT create, edit, or delete any file under `src/` or `tests/` (or modify build/Docker/config files) unless an approved change directory exists at `specs/changes/<NNN-name>/` containing `spec.md`, `plan.md`, `tasks.md`, and `test-plan.md`.
2. If the user asks directly for a code change or bugfix without a spec, first inspect the codebase read-only, create the change package under `specs/changes/<NNN-name>/`, and stop at the **`[HUMAN APPROVAL GATE]`** unless the user has already explicitly approved that exact spec and plan.

## Rule 2: Mandatory Reading Order

Before authoring a new specification or implementing an approved wave, read:
1. `AGENTS.md`
2. `specs/CONSTITUTION.md`
3. Affected baseline module(s) in `specs/baseline/`
4. Relevant ADRs in `specs/adr/`

## Rule 3: Mandatory 6-Stage Change Lifecycle

Every change must execute in strict order:
1. **Specify** -> `specs/changes/<NNN-name>/spec.md`
2. **Plan** -> `specs/changes/<NNN-name>/plan.md`
3. **Break down** -> `specs/changes/<NNN-name>/tasks.md` and `test-plan.md`
4. **`[HUMAN APPROVAL GATE]`** -> Explicit user approval before touching `src/` or `tests/`
5. **Implement** -> Orchestrated waves per `tasks.md`
6. **Verify & Sync Baseline** -> Real `dotnet build` + `dotnet test`, `verification.md`, and synchronized `specs/baseline/`

## Rule 4: 1:1 Requirement Traceability

1. Every functional and non-functional requirement in `spec.md` must have a unique ID matching `REQ-<DOMAIN>-<NR>` (or `REQ-<DOMAIN>-FIX-<NR>` for bugfixes).
2. Every `REQ-*` must map to:
   - At least one atomic task in `tasks.md`
   - At least one test case in `test-plan.md`
   - Real xUnit test method(s) decorated with `[Trait("Requirement", "REQ-...")]`
   - An evidence row in `verification.md`

## Rule 5: Constitutional Compliance

All plans and code must obey `specs/CONSTITUTION.md`:
- Clean Architecture layer isolation (`Domain` has zero EF Core/ASP.NET/third-party dependencies; `TreatWarningsAsErrors` stays clean).
- Security hygiene (no plaintext secrets in code/logs/API, `ISecretProtector`, `[ValidateAntiForgeryToken]` on all state-changing MVC POSTs, `TimeProvider` instead of `DateTime.UtcNow`).
- Dual-school verification (London Unit Tests + Testcontainers MS SQL Integration Tests).
- Language split (English codebase/SQL/comments, Polish UI/user messages).

## Rule 6: Orchestrated Wave Execution

1. Parallel sub-agents in an implementation wave MUST have **disjoint write-path ownership** declared in `tasks.md`.
2. Shared Domain contracts, Application interfaces/DTOs, and EF Core migrations run in an initial sequential foundation wave before parallel worker waves.
3. Sub-agents must NEVER execute `dotnet build` or `dotnet test` concurrently against the same `Profitics.sln` / `obj/` / `bin/`.

## Rule 7: Baseline Synchronization & Anti-Drift

1. Never leave `specs/baseline/` out of date after an implementation wave completes.
2. Never re-introduce duplicate competing specs under `docs/`; `specs/` is the single source of truth.
3. A change package is complete only when `verification.md` is filled with observed build/test output, `specs/baseline/` is synced, and `spec.md` status is updated to `DONE`.
