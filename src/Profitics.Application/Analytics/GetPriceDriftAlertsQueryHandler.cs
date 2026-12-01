using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Analytics;

/// <summary>
/// Queries supplier unit net price drift alerts exceeding the specified percentage threshold.
/// </summary>
public sealed class GetPriceDriftAlertsQueryHandler : IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>>
{
    private readonly IAnalyticsReadRepository _analyticsReadRepository;

    public GetPriceDriftAlertsQueryHandler(IAnalyticsReadRepository analyticsReadRepository)
    {
        _analyticsReadRepository = analyticsReadRepository;
    }

    public async Task<Result<IReadOnlyList<PriceDriftAlertDto>>> HandleAsync(
        GetPriceDriftAlertsQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.DateFrom > query.DateTo)
        {
            return new Error("Analytics.InvalidDateRange", "DateFrom cannot be later than DateTo.", ErrorType.Validation);
        }

        if (query.ThresholdPercent < 0m)
        {
            return new Error("Analytics.InvalidThreshold", "Threshold percent cannot be negative.", ErrorType.Validation);
        }

        var alerts = await _analyticsReadRepository.GetPriceDriftAlertsAsync(
            query.DateFrom,
            query.DateTo,
            query.ThresholdPercent,
            cancellationToken);

        return Result.Success(alerts);
    }
}
