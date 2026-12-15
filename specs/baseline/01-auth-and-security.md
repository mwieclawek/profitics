# Baseline 01 — Authentication, Users & Security

- **Baseline Status:** Synchronized with code (`2026-12-15`, post-Change `003-azure-free-tier-readiness`)
- **Key Files:** `AppUser.cs`, `UserRole.cs`, `AspNetPasswordHasher.cs`, `DataProtectionSecretProtector.cs`, `LoginCommandHandler.cs`, `ChangePasswordCommandHandler.cs`, `AccountController.cs`, `CronApiController.cs`, `MustChangePasswordMiddleware.cs`, `ProfiticsWebAppBuilder.cs`, `AppDbContext.cs`, `_Layout.cshtml`, `UserRepository.cs`

---

## 1. User Model & Password Hashing

- **`AppUser` (`dbo.AppUsers`):** `Id (Guid)`, `Email` (trimmed, lowercased, max 256, requires `@`, unique index `UX_AppUsers_Email`), `DisplayName` (max 150), `PasswordHash` (PBKDF2 via ASP.NET Core `PasswordHasher<AppUser>`), `Role` (`UserRole`: `Admin = 1`, `User = 2`), `MustChangePassword`, `IsActive`, `CreatedAtUtc`, `LastLoginAtUtc`.
- **`AppUser.ChangePassword(string newPasswordHash)`:** Replaces hash and clears `MustChangePassword = false` (takes only the new hash; does not take a timestamp).
- **`ChangePasswordCommandHandler`:** Verifies current password via `IPasswordHasherService.VerifyPassword`, enforces `NewPassword.Length >= 8`, hashes, and commits via `IUnitOfWork`.
- **`LoginCommandHandler`:** Normalizes email, loads user, checks `!user.IsActive` -> `DomainErrors.Auth.UserInactive`, verifies password -> `DomainErrors.Auth.InvalidCredentials`, calls `user.RecordLogin(utcNow)`, commits, and returns `AuthenticatedUserDto`.

---

## 2. Session Cookie, Pipeline & Middleware

1. **Cookie Authentication (`ProfiticsWebAppBuilder.cs`):**
   - Scheme: `CookieAuthenticationDefaults.AuthenticationScheme`, Cookie name: `Profitics.Auth`.
   - Flags: `HttpOnly = true`, `SameSite = SameSiteMode.Lax`, `SlidingExpiration = true`, `ExpireTimeSpan = 8h`.
   - `LoginPath = "/Account/Login"`, `AccessDeniedPath = "/Account/Login"`.
   - `/api/*` auth failures return JSON RFC 7807 `ProblemDetails` (`401` `Auth.Unauthorized` or `403` `Auth.Forbidden`) instead of HTML redirects.
2. **Global Authorization Policy & Proxy Headers:**
   - `FallbackPolicy = RequireAuthenticatedUser()` protects all MVC controllers, REST API controllers, and mapped endpoints.
   - Public endpoints (`[AllowAnonymous]`): `GET/POST /Account/Login`, DB-free liveness `GET /health`, SQL readiness `GET /health/ready`, and static `wwwroot/*` assets (`/css/*`, `/icons/*`, `/manifest.json`, `/sw.js`).
   - **External Cron Auth (`POST /api/cron/daily-sync`):** Annotated `[AllowAnonymous]` against cookie auth and guarded by mandatory `X-Cron-Secret` header compared in constant time (`SHA256` + `CryptographicOperations.FixedTimeEquals`) against `Cron:ApiKey` (`503 Service Unavailable` when unconfigured, `401 Unauthorized` on mismatch).
   - **Reverse Proxy (`UseForwardedHeaders`):** Enabled automatically when `ForwardedHeaders:Enabled` is `true` (default in non-`Development`), trusting `XForwardedFor | XForwardedProto | XForwardedHost` with cleared `KnownNetworks`/`KnownProxies`.
   - **Swagger (`/swagger*`):** Gated by `Swagger:Enabled` (`true` in `Development`, `false` in `Production`). When enabled, guarded by cookie auth middleware; `_Layout.cshtml` hides the `Swagger API` nav link when disabled.
   - **Hangfire (`/hangfire`):** Enabled when `Hangfire:Enabled` is `true` (default `true` locally, `false` on Azure); guarded by `AuthenticatedDashboardAuthorizationFilter` (`User.Identity?.IsAuthenticated == true`); `_Layout.cshtml` hides the `Hangfire` nav link when disabled.
3. **`MustChangePasswordMiddleware`:**
   - Reads claim `"must_change_password" == "true"` (defined via `MustChangePasswordClaimType`).
   - Allowlisted paths: `/Account/ChangePassword`, `/Account/Logout`, `/Account/Login`, `/health`, `/css/`, `/icons/`, `/manifest.json`, `/sw.js`.
   - For `/api*` requests: returns `403 Forbidden` `ProblemDetails` (`errorCode: "Auth.MustChangePassword"`).
   - For non-API requests: redirects (`302`) to `/Account/ChangePassword`.
4. **CSRF Protection:**
   - All state-changing MVC `[HttpPost]` actions across `AccountController`, `InvoicesController`, `RulesController`, `SettingsController`, and `UploadsController` carry `[ValidateAntiForgeryToken]`.
5. **Data Protection & Secret Encryption:**
   - `DataProtectionSecretProtector` wraps `IDataProtectionProvider.CreateProtector("Profitics.KsefSecrets.v1")` with `SetApplicationName("Profitics")`.
   - Key ring persistence is controlled by `DataProtection:Storage` (`"Database"` default via `PersistKeysToDbContext<AppDbContext>()` into `dbo.DataProtectionKeys`, migration `AddDataProtectionKeys`; `"FileSystem"` override using `DataProtection:KeyRingPath` for Desktop and isolated tests).
   - `MaskSecret` returns `"****"` when shorter than 4 chars, otherwise `"****-{last4}"`.

---

## 3. Baseline Requirements (`REQ-AUTH-*`)

| ID | Description | Primary Implementation |
| :--- | :--- | :--- |
| `REQ-AUTH-01` | Cookie session auth with global `FallbackPolicy`, `401/403` JSON `ProblemDetails` for `/api/*`, and public allowlist limited to `/Account/Login`, `/health`, and static assets. | `ProfiticsWebAppBuilder.cs`, `AccountController.cs` |
| `REQ-AUTH-02` | Forced password change on first login via `MustChangePasswordMiddleware` (`302` MVC / `403` API). | `MustChangePasswordMiddleware.cs`, `ChangePasswordCommandHandler.cs` |
| `REQ-AUTH-03` | Secret encryption at rest (`ISecretProtector`) and masked UI/API secret projection. | `DataProtectionSecretProtector.cs` |
| `REQ-AUTH-04` | `[ValidateAntiForgeryToken]` enforced on every MVC `[HttpPost]` action. | All MVC Controllers |

---

## 4. Known Technical Debt / Audited Gaps

1. **Roles not enforced:** `UserRole` (`Admin`, `User`) is stored as a claim, but no `[Authorize(Roles = "Admin")]` guards exist on `/Settings/Ksef`, `/hangfire`, `/swagger`, or `/Rules`.
2. **Weak password rules & reuse:** `ChangePasswordCommandHandler` checks only `Length >= 8` and does not block re-entering the current password.
3. **Inactive account enumeration:** `LoginCommandHandler` checks `!user.IsActive` before `VerifyPassword`.
4. **No live principal revalidation:** Deactivating a user does not invalidate an active 8-hour cookie before expiration.
5. **`Cookie.SecurePolicy` unspecified:** Defaults to `SameAsRequest`.
6. **Admin default password fallback in non-Dev:** `SystemBaselineSeeder` falls back to `"Admin123!"` if `AUTH_DEFAULT_ADMIN_PASSWORD` / `Auth:DefaultAdminPassword` are unset, regardless of `ASPNETCORE_ENVIRONMENT`.
7. **Duplicate AntiForgery token on Logout:** `Views/Shared/_Layout.cshtml` includes both `<form asp-action="Logout">` TagHelper and `@Html.AntiForgeryToken()`.
