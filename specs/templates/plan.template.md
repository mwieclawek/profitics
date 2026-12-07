# Implementation Plan: `<NNN-change-name>`

- **Change ID:** `<NNN-change-name>`
- **Specification:** `specs/changes/<NNN-change-name>/spec.md`
- **Constitutional Alignment:** Verified against `specs/CONSTITUTION.md`

---

## 1. Architecture Overview

Concise summary and Mermaid diagram (flowchart or sequence diagram) showing how components interact across Clean Architecture layers.

---

## 2. Layer-by-Layer Design

### 2.1 `Profitics.Domain`
- New/modified entities, value objects, enums, and domain invariants (no external dependencies).

### 2.2 `Profitics.Application`
- New/modified ports (`Interfaces`), DTOs (`Models`), commands/queries (`Requests`), errors (`DomainErrors`), and handlers.

### 2.3 `Profitics.Infrastructure`
- Persistence: Fluent `IEntityTypeConfiguration<T>`, indexes, repositories, Dapper SQL (if applicable), and EF Core migration `<MigrationName>`.
- External adapters, background workers (`Channel<T>` / `BackgroundService` / Hangfire), resilience policies.

### 2.4 `Profitics.Web` (API & MVC UI)
- REST API endpoints (routes, HTTP verbs, request/response JSON contracts, status codes, `ProblemDetails`).
- MVC Controllers (`[ValidateAntiForgeryToken]` on all POSTs), ViewModels, Razor Views/Partials (100% Polish UI), JS interactions.

---

## 3. Security, Concurrency & Resilience

- Auth / AuthZ / Anti-Forgery / Secret handling checks.
- Concurrency controls, locks, thread-safety (`DbContext` scoping).
- Retry, rate-limiting, timeout, and partial-failure isolation behavior.

---

## 4. Risks, Migration & Backward Compatibility

- Schema migration safety (nullable/default columns for existing rows).
- Existing API / UI backward compatibility.
- Key technical risks and mitigations.
