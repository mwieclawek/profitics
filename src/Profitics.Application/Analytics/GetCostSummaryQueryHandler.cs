using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Analytics;

/// <summary>
/// Retrieves invoice cost breakdown per cost category for the specified date window.
/// </summary>
public sealed class GetCostSummaryQueryHandler : IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>>
{
    private readonly IAnalyticsReadRepository _analyticsReadRepository;

    public GetCostSummaryQueryHandler(IAnalyticsReadRepository analyticsReadRepository)
    {
        _analyticsReadRepository = analyticsReadRepository;
    }

    public async Task<Result<IReadOnlyList<CostCategorySummaryDto>>> HandleAsync(
        GetCostSummaryQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.DateFrom > query.DateTo)
        {
            return new Error("Analytics.InvalidDateRange", "DateFrom cannot be later than DateTo.", ErrorType.Validation);
        }

        var summary = await _analyticsReadRepository.GetCostSummaryByCategoryAsync(
            query.DateFrom,
            query.DateTo,
            cancellationToken);

        return Result.Success(summary);
    }
}
