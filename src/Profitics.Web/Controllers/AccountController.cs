using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Web.Middleware;
using Profitics.Web.Models;

namespace Profitics.Web.Controllers;

/// <summary>
/// Handles cookie-based user sign-in, sign-out, and forced or self-service password changes.
/// </summary>
public sealed class AccountController : Controller
{
    private readonly ICommandHandler<LoginCommand, AuthenticatedUserDto> _loginHandler;
    private readonly ICommandHandler<ChangePasswordCommand, UnitValue> _changePasswordHandler;

    public AccountController(
        ICommandHandler<LoginCommand, AuthenticatedUserDto> loginHandler,
        ICommandHandler<ChangePasswordCommand, UnitValue> changePasswordHandler)
    {
        _loginHandler = loginHandler;
        _changePasswordHandler = changePasswordHandler;
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            if (IsMustChangePasswordActive())
            {
                return RedirectToAction(nameof(ChangePassword));
            }

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }

            return RedirectToAction("Index", "Dashboard");
        }

        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await _loginHandler.HandleAsync(
            new LoginCommand(model.Email, model.Password),
            cancellationToken);

        if (result.IsFailure)
        {
            ModelState.AddModelError(string.Empty, result.Error.Message);
            return View(model);
        }

        var user = result.Value;
        await SignInUserAsync(
            user.UserId,
            user.Email,
            user.DisplayName,
            user.Role.ToString(),
            user.MustChangePassword,
            model.RememberMe);

        if (user.MustChangePassword)
        {
            return RedirectToAction(nameof(ChangePassword));
        }

        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
        {
            return LocalRedirect(model.ReturnUrl);
        }

        return RedirectToAction("Index", "Dashboard");
    }

    [HttpGet]
    public IActionResult ChangePassword()
    {
        return View(new ChangePasswordViewModel
        {
            IsForced = IsMustChangePasswordActive()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordViewModel model,
        CancellationToken cancellationToken = default)
    {
        model.IsForced = IsMustChangePasswordActive();

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var userIdRaw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdRaw, out var userId))
        {
            return Challenge();
        }

        var result = await _changePasswordHandler.HandleAsync(
            new ChangePasswordCommand(userId, model.CurrentPassword, model.NewPassword),
            cancellationToken);

        if (result.IsFailure)
        {
            ModelState.AddModelError(string.Empty, result.Error.Message);
            return View(model);
        }

        var email = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        var displayName = User.FindFirstValue(ClaimTypes.Name) ?? email;
        var role = User.FindFirstValue(ClaimTypes.Role) ?? "User";

        var authResult = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var isPersistent = authResult.Properties?.IsPersistent ?? false;

        await SignInUserAsync(
            userId,
            email,
            displayName,
            role,
            mustChangePassword: false,
            isPersistent);

        TempData["SuccessMessage"] = "Hasło zostało pomyślnie zmienione.";
        return RedirectToAction("Index", "Dashboard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    private async Task SignInUserAsync(
        Guid userId,
        string email,
        string displayName,
        string role,
        bool mustChangePassword,
        bool isPersistent)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Email, email),
            new(ClaimTypes.Name, displayName),
            new(ClaimTypes.Role, role),
            new(MustChangePasswordMiddleware.MustChangePasswordClaimType, mustChangePassword ? "true" : "false")
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = isPersistent,
                AllowRefresh = true
            });
    }

    private bool IsMustChangePasswordActive() =>
        string.Equals(
            User.FindFirstValue(MustChangePasswordMiddleware.MustChangePasswordClaimType),
            "true",
            StringComparison.OrdinalIgnoreCase);
}
