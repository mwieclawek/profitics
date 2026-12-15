using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Web.Api;

namespace Profitics.Web.Api;

/// <summary>
/// Authenticated machine-to-machine endpoint for external scheduled cron triggers
/// running KSeF incremental sync and overdue invoice transitions synchronously.
/// </summary>
[ApiController]
[Route("api/cron")]
[Produces("application/json")]
[AllowAnonymous]
public sealed class CronApiController : ControllerBase
{
    public const string SecretHeaderName = "X-Cron-Secret";

    private readonly IConfiguration _configuration;
    private readonly ICommandHandler<RunDailyCronSyncCommand, CronDailySyncResultDto> _handler;

    public CronApiController(
        IConfiguration configuration,
        ICommandHandler<RunDailyCronSyncCommand, CronDailySyncResultDto> handler)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    [HttpPost("daily-sync")]
    [ProducesResponseType(typeof(CronDailySyncResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RunDailySync(CancellationToken cancellationToken = default)
    {
        var configuredApiKey = _configuration["Cron:ApiKey"];
        if (string.IsNullOrWhiteSpace(configuredApiKey))
        {
            return CreateProblemResult(
                StatusCodes.Status503ServiceUnavailable,
                "Service Unavailable",
                "Klucz Cron:ApiKey nie został skonfigurowany na serwerze.",
                "Cron.NotConfigured");
        }

        var providedSecret = Request.Headers.TryGetValue(SecretHeaderName, out var headerValues)
            ? headerValues.ToString()
            : null;

        if (!IsSecretValid(configuredApiKey, providedSecret))
        {
            return CreateProblemResult(
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Brak poprawnego nagłówka X-Cron-Secret.",
                "Cron.Unauthorized");
        }

        var result = await _handler.HandleAsync(new RunDailyCronSyncCommand(), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return Ok(result.Value);
    }

    public static bool IsSecretValid(string configuredSecret, string? providedSecret)
    {
        if (string.IsNullOrWhiteSpace(configuredSecret) || string.IsNullOrWhiteSpace(providedSecret))
        {
            return false;
        }

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredSecret));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedSecret));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    private ObjectResult CreateProblemResult(int statusCode, string title, string detail, string errorCode)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Type = $"https://profitics.local/errors/{errorCode}",
            Instance = HttpContext.Request.Path.Value
        };
        problem.Extensions["errorCode"] = errorCode;

        return new ObjectResult(problem)
        {
            StatusCode = statusCode
        };
    }
}
