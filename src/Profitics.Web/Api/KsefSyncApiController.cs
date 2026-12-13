using Microsoft.AspNetCore.Mvc;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/ksef/sync")]
[Produces("application/json")]
public sealed class KsefSyncApiController : ControllerBase
{
    private readonly TimeProvider _timeProvider;

    public KsefSyncApiController(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    [HttpGet("status")]
    [ProducesResponseType(typeof(KsefSyncStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatus(
        [FromServices] IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetKsefSyncStatusQuery(), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpPost("backfill")]
    [ProducesResponseType(typeof(KsefSyncStatusDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartBackfill(
        [FromBody] StartKsefBackfillRequest? request,
        [FromServices] ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto> handler,
        CancellationToken cancellationToken = default)
    {
        var resolvedRange = ResolveBackfillRangeUtc(request, _timeProvider);
        if (resolvedRange.IsFailure)
        {
            return resolvedRange.Error.ToProblemResult(HttpContext);
        }

        var result = await handler.HandleAsync(
            new StartKsefBackfillCommand(resolvedRange.Value.FromUtc, resolvedRange.Value.ToUtc),
            cancellationToken);

        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return AcceptedAtAction(nameof(GetStatus), result.Value);
    }

    [HttpPost("incremental")]
    [ProducesResponseType(typeof(KsefSyncStatusDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartIncremental(
        [FromServices] ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new StartKsefIncrementalSyncCommand(), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return AcceptedAtAction(nameof(GetStatus), result.Value);
    }

    [HttpPost("cancel")]
    [ProducesResponseType(typeof(KsefSyncStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelSync(
        [FromServices] ICommandHandler<CancelKsefSyncCommand, KsefSyncStatusDto> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new CancelKsefSyncCommand(), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpGet("logs")]
    [ProducesResponseType(typeof(IReadOnlyList<KsefSyncLogDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLogs(
        [FromServices] IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>> handler,
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetKsefSyncLogsQuery(take), cancellationToken);
        return result.ToActionResult(this);
    }

    internal static Result<(DateTime FromUtc, DateTime ToUtc)> ResolveBackfillRangeUtc(
        StartKsefBackfillRequest? request,
        TimeProvider timeProvider)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var todayLocal = PolishTimeHelper.GetToday(timeProvider);

        if (request is null)
        {
            return DomainErrors.KsefApi.InvalidDateRange("Wybierz okres lub własny zakres dat do pobrania historii z KSeF.");
        }

        if (!string.IsNullOrWhiteSpace(request.Preset))
        {
            var months = request.Preset.Trim().ToLowerInvariant() switch
            {
                "1m" => 1,
                "3m" => 3,
                "6m" => 6,
                "12m" => 12,
                _ => 0
            };

            if (months == 0)
            {
                return DomainErrors.KsefApi.InvalidDateRange("Nieobsługiwany preset zakresu dat. Dostępne: 1m, 3m, 6m, 12m.");
            }

            var fromLocal = todayLocal.AddMonths(-months);
            var fromUtc = PolishTimeHelper.GetLocalDateStartUtc(fromLocal);
            return Result.Success((fromUtc, utcNow));
        }

        if (!request.FromDate.HasValue || !request.ToDate.HasValue)
        {
            return DomainErrors.KsefApi.InvalidDateRange("Podaj obie daty zakresu (Data od i Data do) lub wybierz preset.");
        }

        if (request.FromDate.Value > request.ToDate.Value)
        {
            return DomainErrors.KsefApi.InvalidDateRange("Data początkowa nie może być późniejsza niż data końcowa.");
        }

        var customFromUtc = PolishTimeHelper.GetLocalDateStartUtc(request.FromDate.Value);
        var customToUtc = request.ToDate.Value >= todayLocal
            ? utcNow
            : PolishTimeHelper.GetLocalDateStartUtc(request.ToDate.Value.AddDays(1)).AddTicks(-1);

        return Result.Success((customFromUtc, customToUtc));
    }
}

public sealed record StartKsefBackfillRequest(
    string? Preset = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null);
