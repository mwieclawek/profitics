using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/v1/ksef")]
[Produces("application/json")]
public sealed class KsefApiController : ControllerBase
{
    [HttpPost("sync")]
    [ProducesResponseType(typeof(KsefSyncResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> TriggerSync(
        [FromServices] ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto> handler,
        [FromQuery] DateTime? overrideFromUtc = null,
        [FromQuery] DateTime? overrideToUtc = null,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(
            new SyncKsefInvoicesCommand(overrideFromUtc, overrideToUtc),
            cancellationToken);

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
}
