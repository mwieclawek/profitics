using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Analytics;

/// <summary>
/// Queries monthly Food Cost % and Beverage Cost % trend series for an inclusive calendar month window.
/// </summary>
public sealed class GetMonthlyCostTrendQueryHandler : IQueryHandler<GetMonthlyCostTrendQuery, IReadOnlyList<MonthlyCostTrendPointDto>>
{
    private readonly IAnalyticsReadRepository _analyticsReadRepository;
    private readonly TimeProvider _timeProvider;

    public GetMonthlyCostTrendQueryHandler(
        IAnalyticsReadRepository analyticsReadRepository,
        TimeProvider timeProvider)
    {
        _analyticsReadRepository = analyticsReadRepository;
        _timeProvider = timeProvider;
    }

    public async Task<Result<IReadOnlyList<MonthlyCostTrendPointDto>>> HandleAsync(
        GetMonthlyCostTrendQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.Months <= 0)
        {
            return new Error("Analytics.InvalidMonthsCount", "Months count must be greater than zero.", ErrorType.Validation);
        }

        var today = PolishTimeHelper.GetToday(_timeProvider);
        var months = Math.Min(query.Months, 24);
        var firstDayOfCurrentMonth = new DateOnly(today.Year, today.Month, 1);
        var dateFrom = firstDayOfCurrentMonth.AddMonths(-(months - 1));

        var trend = await _analyticsReadRepository.GetMonthlyCostTrendAsync(
            dateFrom,
            today,
            cancellationToken);

        return Result.Success(trend);
    }
}
