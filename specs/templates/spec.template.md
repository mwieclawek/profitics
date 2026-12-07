# Change Specification: `<NNN-change-name>`

- **Change ID:** `<NNN-change-name>`
- **Status:** `DRAFT` <!-- DRAFT | APPROVED | IN_PROGRESS | DONE -->
- **Domain:** `<Auth | KSeF | Categorization | Payments | Sales | Analytics | Storage | Desktop>`
- **Author:** `<Agent / Author>`
- **Date:** `<YYYY-MM-DD>`
- **Baseline References:** `specs/baseline/<module>.md`

---

## 1. Problem Statement & Business Context

Describe the problem being solved, why it matters for HoReCa operations in Profitics, and what gap exists in the current baseline.

---

## 2. Scope

### In Scope
- Bullet list of capabilities included in this change.

### Out of Scope
- Bullet list of explicitly excluded capabilities to prevent scope creep.

---

## 3. Requirements (`REQ-<DOMAIN>-<NR>`)

| ID | Type | Priority | Requirement Summary |
| :--- | :--- | :--- | :--- |
| `REQ-<DOM>-01` | Functional | Must | Concise, testable statement |
| `REQ-<DOM>-02` | Non-Functional | Must | Concise, measurable statement |

---

## 4. Detailed Acceptance Criteria (Given / When / Then)

### `REQ-<DOM>-01`: `<Short Title>`
- **Given** `<initial precondition or state>`
- **When** `<action or trigger>`
- **Then** `<observable outcome, status code, DB state, or UI behavior>`

### `REQ-<DOM>-02`: `<Short Title>`
- **Given** `<initial precondition or state>`
- **When** `<action or trigger>`
- **Then** `<observable outcome>`

---

## 5. Edge Cases & Error Semantics

| Scenario | Expected Handling / Error Code | HTTP Status (API) |
| :--- | :--- | :--- |
| `<edge case>` | `<Result.Failure / retry / skip>` | `<400 / 409 / 503>` |

---

## 6. Open Questions & Decisions Needed

- [ ] `<Question or decision requiring human confirmation at the Approval Gate>`
