using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Application.Payments;

/// <summary>
/// Retrieves open invoice liabilities partitioned into overdue, 7-day, and 14-day horizons.
/// </summary>
public sealed class GetUpcomingLiabilitiesQueryHandler
    : IQueryHandler<GetUpcomingLiabilitiesQuery, UpcomingLiabilitiesDto>
{
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly TimeProvider _timeProvider;

    public GetUpcomingLiabilitiesQueryHandler(
        IInvoiceRepository invoiceRepository,
        TimeProvider timeProvider)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<UpcomingLiabilitiesDto>> HandleAsync(
        GetUpcomingLiabilitiesQuery query,
        CancellationToken cancellationToken = default)
    {
        var today = PolishTimeHelper.GetToday(_timeProvider);
        var openLiabilities = await _invoiceRepository.GetOpenLiabilitiesAsync(today, cancellationToken);

        var normalizedItems = openLiabilities
            .Where(item => item.PaymentStatus != PaymentStatus.Paid)
            .Select(item =>
            {
                var remainingAmount = decimal.Round(
                    Math.Max(0.00m, item.TotalGross - item.PaidAmount),
                    2,
                    MidpointRounding.AwayFromZero);

                var daysUntilDue = item.DueDate.DayNumber - today.DayNumber;
                var effectiveStatus = item.DueDate < today ? PaymentStatus.Overdue : item.PaymentStatus;

                return item with
                {
                    DaysUntilDue = daysUntilDue,
                    RemainingAmount = remainingAmount,
                    PaymentStatus = effectiveStatus
                };
            })
            .Where(item => item.RemainingAmount > 0.00m)
            .OrderBy(item => item.DueDate)
            .ThenBy(item => item.InvoiceNumber, StringComparer.Ordinal)
            .ToList();

        var sevenDayCutoff = today.AddDays(7);
        var fourteenDayCutoff = today.AddDays(14);

        var overdueItems = normalizedItems
            .Where(item => item.DueDate < today)
            .ToList();

        var dueWithin7DaysItems = normalizedItems
            .Where(item => item.DueDate >= today && item.DueDate <= sevenDayCutoff)
            .ToList();

        var dueWithin14DaysItems = normalizedItems
            .Where(item => item.DueDate >= today && item.DueDate <= fourteenDayCutoff)
            .ToList();

        var result = new UpcomingLiabilitiesDto(
            today,
            overdueItems.Sum(item => item.RemainingAmount),
            overdueItems.Count,
            dueWithin7DaysItems.Sum(item => item.RemainingAmount),
            dueWithin7DaysItems.Count,
            dueWithin14DaysItems.Sum(item => item.RemainingAmount),
            dueWithin14DaysItems.Count,
            overdueItems,
            dueWithin7DaysItems,
            dueWithin14DaysItems);

        return Result.Success(result);
    }
}
