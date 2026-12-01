using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/v1/analytics")]
[Produces("application/json")]
public sealed class AnalyticsApiController : ControllerBase
{
    private readonly TimeProvider _timeProvider;

    public AnalyticsApiController(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    [HttpGet("cost-summary")]
    [ProducesResponseType(typeof(IReadOnlyList<CostCategorySummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCostSummary(
        [FromServices] IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>> handler,
        [FromQuery] DateOnly? dateFrom = null,
        [FromQuery] DateOnly? dateTo = null,
        CancellationToken cancellationToken = default)
    {
        var (from, to) = ResolveDateRange(dateFrom, dateTo);
        var result = await handler.HandleAsync(new GetCostSummaryQuery(from, to), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpGet("food-cost")]
    [ProducesResponseType(typeof(FoodBeverageCostKpiDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFoodCost(
        [FromServices] IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto> handler,
        [FromQuery] DateOnly? dateFrom = null,
        [FromQuery] DateOnly? dateTo = null,
        CancellationToken cancellationToken = default)
    {
        var (from, to) = ResolveDateRange(dateFrom, dateTo);
        var result = await handler.HandleAsync(new GetFoodBeverageCostQuery(from, to), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpGet("monthly-trend")]
    [ProducesResponseType(typeof(IReadOnlyList<MonthlyCostTrendPointDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMonthlyTrend(
        [FromServices] IQueryHandler<GetMonthlyCostTrendQuery, IReadOnlyList<MonthlyCostTrendPointDto>> handler,
        [FromQuery] int months = 4,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetMonthlyCostTrendQuery(months), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpGet("price-alerts")]
    [ProducesResponseType(typeof(IReadOnlyList<PriceDriftAlertDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPriceAlerts(
        [FromServices] IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>> handler,
        [FromQuery] DateOnly? dateFrom = null,
        [FromQuery] DateOnly? dateTo = null,
        [FromQuery] decimal thresholdPercent = 5.00m,
        CancellationToken cancellationToken = default)
    {
        var (from, to) = ResolveDateRange(dateFrom, dateTo);
        var result = await handler.HandleAsync(new GetPriceDriftAlertsQuery(from, to, thresholdPercent), cancellationToken);
        return result.ToActionResult(this);
    }

    private (DateOnly From, DateOnly To) ResolveDateRange(DateOnly? dateFrom, DateOnly? dateTo)
    {
        var today = PolishTimeHelper.GetToday(_timeProvider);
        var to = dateTo ?? today;
        var from = dateFrom ?? to.AddDays(-29);
        return from <= to ? (from, to) : (to, from);
    }
}
