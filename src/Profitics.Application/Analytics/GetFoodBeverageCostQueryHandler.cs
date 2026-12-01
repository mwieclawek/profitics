using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Analytics;

/// <summary>
/// Retrieves Food Cost %, Beverage Cost %, discounts, and theoretical POS cost KPIs
/// for the specified date window.
/// </summary>
public sealed class GetFoodBeverageCostQueryHandler : IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto>
{
    private readonly IAnalyticsReadRepository _analyticsReadRepository;

    public GetFoodBeverageCostQueryHandler(IAnalyticsReadRepository analyticsReadRepository)
    {
        _analyticsReadRepository = analyticsReadRepository;
    }

    public async Task<Result<FoodBeverageCostKpiDto>> HandleAsync(
        GetFoodBeverageCostQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.DateFrom > query.DateTo)
        {
            return new Error("Analytics.InvalidDateRange", "DateFrom cannot be later than DateTo.", ErrorType.Validation);
        }

        var kpis = await _analyticsReadRepository.GetFoodAndBeverageCostKpisAsync(
            query.DateFrom,
            query.DateTo,
            cancellationToken);

        return kpis;
    }
}
