using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/v1/liabilities")]
[Produces("application/json")]
public sealed class LiabilitiesApiController : ControllerBase
{
    [HttpGet("upcoming")]
    [ProducesResponseType(typeof(UpcomingLiabilitiesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUpcoming(
        [FromServices] IQueryHandler<GetUpcomingLiabilitiesQuery, UpcomingLiabilitiesDto> handler,
        [FromQuery] int days = 14,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetUpcomingLiabilitiesQuery(days), cancellationToken);
        return result.ToActionResult(this);
    }
}
