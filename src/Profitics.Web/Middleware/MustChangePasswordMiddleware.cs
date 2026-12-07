using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Middleware;

/// <summary>
/// Enforces mandatory password change on first login by redirecting MVC traffic to
/// <c>/Account/ChangePassword</c> and returning <c>403 Forbidden</c> ProblemDetails for API calls.
/// </summary>
public sealed class MustChangePasswordMiddleware
{
    public const string MustChangePasswordClaimType = "must_change_password";

    private readonly RequestDelegate _next;

    public MustChangePasswordMiddleware(RequestDelegate next)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.User.Identity?.IsAuthenticated == true)
        {
            var mustChangeClaim = context.User.FindFirst(MustChangePasswordClaimType)?.Value;
            if (string.Equals(mustChangeClaim, "true", StringComparison.OrdinalIgnoreCase) &&
                !IsAllowedDuringForcedPasswordChange(context.Request.Path))
            {
                if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    var problem = new ProblemDetails
                    {
                        Status = StatusCodes.Status403Forbidden,
                        Title = "Password Change Required",
                        Detail = "Przed korzystaniem z API wymagana jest zmiana hasła.",
                        Type = "https://profitics.local/errors/Auth.MustChangePassword",
                        Instance = context.Request.Path.Value
                    };
                    problem.Extensions["errorCode"] = "Auth.MustChangePassword";

                    await context.Response.WriteAsJsonAsync(
                        problem,
                        options: null,
                        contentType: "application/problem+json",
                        cancellationToken: context.RequestAborted);
                    return;
                }

                context.Response.Redirect("/Account/ChangePassword");
                return;
            }
        }

        await _next(context);
    }

    private static bool IsAllowedDuringForcedPasswordChange(PathString path) =>
        path.StartsWithSegments("/Account/ChangePassword", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/Account/Logout", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/Account/Login", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/icons", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/manifest.json", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("/sw.js", StringComparison.OrdinalIgnoreCase);
}
