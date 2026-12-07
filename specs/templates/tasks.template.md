# Task Breakdown: `<NNN-change-name>`

- **Change ID:** `<NNN-change-name>`
- **Specification:** `specs/changes/<NNN-change-name>/spec.md`
- **Plan:** `specs/changes/<NNN-change-name>/plan.md`

---

## Wave Execution Rules
1. Execute waves strictly in order (`Wave 1 -> Wave 2 -> Wave 3 -> Wave 4`).
2. Within a wave, each agent MUST modify **only** its assigned `Owned Paths`.
3. Never run `dotnet build` or `dotnet test` concurrently across agents; run builds sequentially at wave exit gates.

---

## Wave 1 — Domain & Persistence Foundation (`Domain & Persistence Agent`)
- **Owned Paths:** `src/Profitics.Domain/**`, `src/Profitics.Application/Common/**`, `src/Profitics.Infrastructure/Persistence/**`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T1.1` | `REQ-...` | `<task>` | `<paths>` |

---

## Wave 2 — Engine, Application & Background Services (`<Agent Name>`)
- **Owned Paths:** `...`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T2.1` | `REQ-...` | `<task>` | `<paths>` |

---

## Wave 3 — Web UI & REST API (`Web UI & API Agent`)
- **Owned Paths:** `src/Profitics.Web/**`
- **Exit Gate:** `dotnet build Profitics.sln -c Release` passes with 0 errors.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T3.1` | `REQ-...` | `<task>` | `<paths>` |

---

## Wave 4 — QA, Verification & Baseline Sync (`QA & SDD Compliance Agent`)
- **Owned Paths:** `tests/**`, `specs/**`
- **Exit Gate:** `dotnet build` + `dotnet test` 100% green, `verification.md` complete, `specs/baseline/` synced, change status `DONE`.

| Task ID | Requirements | Description | Target Files |
| :--- | :--- | :--- | :--- |
| `T4.1` | `REQ-...` | Implement unit & integration tests with `[Trait("Requirement", "REQ-...")]` | `tests/**` |
| `T4.2` | `ALL` | Run full build + test suite and complete `verification.md` | `specs/changes/<NNN>/verification.md` |
| `T4.3` | `ALL` | Sync `specs/baseline/*.md` and mark change `DONE` | `specs/baseline/*.md` |
