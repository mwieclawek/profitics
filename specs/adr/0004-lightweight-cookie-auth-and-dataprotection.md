# ADR-0004: Lightweight Cookie Auth, DataProtection Key Ring & No EF Identity Overhead

- **Status:** `Accepted`
- **Date:** `2026-12-01` (Migrated to SDD ADR on `2026-12-07`)
- **Related Specs / Changes:** `specs/baseline/01-auth-and-security.md`

---

## Context

Profitics is a single-tenant / small-team HoReCa back-office application that needs authenticated sessions, forced initial password rotation (`MustChangePassword`), and encrypted storage for KSeF tokens/certificates — without adding 7+ ASP.NET Core Identity tables (`AspNetUsers`, `AspNetRoles`, `AspNetUserTokens`, etc.) or external OIDC servers.

---

## Decision

1. Model `AppUser` (`dbo.AppUsers`) directly in `Profitics.Domain` and hash passwords with `Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>` (`AspNetPasswordHasher`).
2. Secure HTTP sessions with ASP.NET Core Cookie Authentication (`Profitics.Auth`, `HttpOnly`, `SameSite=Lax`, 8h sliding), global `FallbackPolicy = RequireAuthenticatedUser()`, `/api/*` `401`/`403` `ProblemDetails` responses, and `MustChangePasswordMiddleware`.
3. Encrypt KSeF tokens and PKCS#12 passwords at rest via `ISecretProtector` (`DataProtectionSecretProtector`) using `IDataProtectionProvider` persisted to `DataProtection:KeyRingPath` (mounted as `dataprotection_keys:/app/keys` in Docker).

---

## Alternatives Considered

1. **Full `Microsoft.AspNetCore.Identity.EntityFrameworkCore`:** Rejected due to schema bloat and EF coupling in `Profitics.Domain`.
2. **Stateless JWT Bearer + custom AES key management:** Rejected to keep cookie CSRF/browser ergonomics simple and reuse ASP.NET Core DataProtection key ring management.

---

## Consequences

### Positive
- Clean single `dbo.AppUsers` table and seamless MVC + same-origin API + Swagger + Hangfire authentication.
- Key ring persistence prevents encrypted KSeF secret loss across container rebuilds.

### Negative / Trade-offs
- Role-based authorization (`Admin` vs `User`) and live principal revocation (`OnValidatePrincipal`) are not yet wired and are tracked as baseline technical debt.
