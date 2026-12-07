# ADR-0001: Clean Architecture, CQRS-Lite & Open-Source Package Governance

- **Status:** `Accepted`
- **Date:** `2026-11-30` (Migrated to SDD ADR on `2026-12-07`)
- **Related Specs / Changes:** `specs/CONSTITUTION.md`, `specs/baseline/00-system-overview.md`

---

## Context

Profitics requires strict separation of domain invariants (Polish NIP mod-11 checksums, monetary rounding, payment state machine, XML/KSeF normalization) from infrastructure concerns (EF Core, SQL Server, Azurite, Hangfire, HTTP). Simultaneously, recent commercial licensing changes in popular .NET OSS libraries (MediatR, FluentAssertions v8+) create licensing risk.

---

## Decision

1. Structure the solution into 5 inward-depending projects (`Desktop -> Web -> Infrastructure -> Application -> Domain`), enforcing `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` on `Domain` and `Application` and keeping `Domain` 100% free of third-party NuGet packages.
2. Implement lightweight `ICommandHandler<TCommand, TResult>` and `IQueryHandler<TQuery, TResult>` contracts inside `Profitics.Application.Common.Messaging`, registered directly with `Microsoft.Extensions.DependencyInjection`.
3. Represent expected domain/validation rejections with functional `Result` / `Result<T>` and typed `Error` records (`ErrorType`) rather than exceptions, and inject `.NET 8 TimeProvider` for deterministic time handling.
4. Pin `FluentAssertions` at `6.12.2` (Apache-2.0) and configure `QuestPDF` with `LicenseType.Community`.

---

## Alternatives Considered

1. **MediatR + Exception-based validation:** Rejected due to commercial licensing uncertainty and exception stack-trace overhead on expected validation/conflict flows.
2. **Transaction Script / Anemic MVC Services:** Rejected because payment invariants and categorization priority would leak into controllers.

---

## Consequences

### Positive
- Zero third-party mediator lock-in; transparent DI wiring and clean call stacks.
- Deterministic unit testing via `FakeTimeProvider` and explicit `Result<T>` assertions.

### Negative / Trade-offs
- Handler registration must be maintained manually in `*ModuleExtensions.cs`.
- Any `IValidator<T>` registered in DI must be explicitly called if FluentValidation pipeline behavior is desired (currently uninvoked by handlers — tracked in baseline debt).
