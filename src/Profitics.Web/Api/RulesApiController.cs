using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class RulesApiController : ControllerBase
{
    [HttpGet("categorization-rules")]
    [ProducesResponseType(typeof(IReadOnlyList<CategorizationRuleDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategorizationRules(
        [FromServices] IQueryHandler<GetCategorizationRulesQuery, IReadOnlyList<CategorizationRuleDto>> handler,
        [FromQuery] bool activeOnly = false,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetCategorizationRulesQuery(activeOnly), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpPost("categorization-rules")]
    [ProducesResponseType(typeof(CategorizationRuleDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateCategorizationRule(
        [FromBody] CreateCategorizationRuleRequest request,
        [FromServices] ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto> handler,
        CancellationToken cancellationToken = default)
    {
        var command = new CreateCategorizationRuleCommand(
            request.RuleType,
            request.Pattern,
            request.TargetCategoryId,
            request.Priority);

        var result = await handler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    [HttpPatch("categorization-rules/{id:guid}/toggle")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ToggleCategorizationRule(
        Guid id,
        [FromBody] ToggleCategorizationRuleRequest request,
        [FromServices] ICommandHandler<ToggleCategorizationRuleCommand, UnitValue> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new ToggleCategorizationRuleCommand(id, request.IsActive), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return Ok(new { RuleId = id, request.IsActive });
    }

    [HttpDelete("categorization-rules/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteCategorizationRule(
        Guid id,
        [FromServices] ICommandHandler<DeleteCategorizationRuleCommand, UnitValue> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new DeleteCategorizationRuleCommand(id), cancellationToken);
        return result.ToNoContentResult(this);
    }

    [HttpGet("sales-rules")]
    [ProducesResponseType(typeof(IReadOnlyList<SalesProductRuleDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSalesRules(
        [FromServices] IQueryHandler<GetSalesProductRulesQuery, IReadOnlyList<SalesProductRuleDto>> handler,
        [FromQuery] bool activeOnly = false,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetSalesProductRulesQuery(activeOnly), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpPost("sales-rules")]
    [ProducesResponseType(typeof(SalesProductRuleDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpsertSalesRule(
        [FromBody] UpsertSalesRuleRequest request,
        [FromServices] ICommandHandler<UpsertSalesProductRuleCommand, SalesProductRuleDto> handler,
        CancellationToken cancellationToken = default)
    {
        var command = new UpsertSalesProductRuleCommand(
            request.MatchType,
            request.Pattern,
            request.TargetSalesCategory,
            request.Priority);

        var result = await handler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    [HttpDelete("sales-rules/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteSalesRule(
        Guid id,
        [FromServices] ICommandHandler<DeleteSalesProductRuleCommand, UnitValue> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new DeleteSalesProductRuleCommand(id), cancellationToken);
        return result.ToNoContentResult(this);
    }

    [HttpGet("categories")]
    [ProducesResponseType(typeof(IReadOnlyList<CostCategoryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategories(
        [FromServices] IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetCostCategoriesQuery(), cancellationToken);
        return result.ToActionResult(this);
    }
}

public sealed record CreateCategorizationRuleRequest(
    RuleType RuleType,
    string Pattern,
    int TargetCategoryId,
    int Priority = 100);

public sealed record ToggleCategorizationRuleRequest(bool IsActive);

public sealed record UpsertSalesRuleRequest(
    SalesRuleMatchType MatchType,
    string Pattern,
    SalesCategory TargetSalesCategory,
    int Priority = 100);
