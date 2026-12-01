using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Controllers;

/// <summary>
/// Renders the main HoReCa cost-control dashboard defaulting to a rolling 30-day window.
/// </summary>
public sealed class DashboardController : Controller
{
    private readonly TimeProvider _timeProvider;
    private readonly IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto> _foodCostHandler;
    private readonly IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>> _costSummaryHandler;
    private readonly IQueryHandler<GetMonthlyCostTrendQuery, IReadOnlyList<MonthlyCostTrendPointDto>> _monthlyTrendHandler;
    private readonly IQueryHandler<GetUpcomingLiabilitiesQuery, UpcomingLiabilitiesDto> _liabilitiesHandler;
    private readonly IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>> _priceAlertsHandler;

    public DashboardController(
        TimeProvider timeProvider,
        IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto> foodCostHandler,
        IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>> costSummaryHandler,
        IQueryHandler<GetMonthlyCostTrendQuery, IReadOnlyList<MonthlyCostTrendPointDto>> monthlyTrendHandler,
        IQueryHandler<GetUpcomingLiabilitiesQuery, UpcomingLiabilitiesDto> liabilitiesHandler,
        IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>> priceAlertsHandler)
    {
        _timeProvider = timeProvider;
        _foodCostHandler = foodCostHandler;
        _costSummaryHandler = costSummaryHandler;
        _monthlyTrendHandler = monthlyTrendHandler;
        _liabilitiesHandler = liabilitiesHandler;
        _priceAlertsHandler = priceAlertsHandler;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? preset = null,
        DateOnly? dateFrom = null,
        DateOnly? dateTo = null,
        CancellationToken cancellationToken = default)
    {
        var (from, to, activePreset) = ResolveDateWindow(preset, dateFrom, dateTo);

        var kpisResult = await _foodCostHandler.HandleAsync(new GetFoodBeverageCostQuery(from, to), cancellationToken);
        var costSummaryResult = await _costSummaryHandler.HandleAsync(new GetCostSummaryQuery(from, to), cancellationToken);
        var trendResult = await _monthlyTrendHandler.HandleAsync(new GetMonthlyCostTrendQuery(4), cancellationToken);
        var liabilitiesResult = await _liabilitiesHandler.HandleAsync(new GetUpcomingLiabilitiesQuery(14), cancellationToken);
        var alertsResult = await _priceAlertsHandler.HandleAsync(new GetPriceDriftAlertsQuery(from, to, 5.00m), cancellationToken);

        if (kpisResult.IsFailure || costSummaryResult.IsFailure || trendResult.IsFailure ||
            liabilitiesResult.IsFailure || alertsResult.IsFailure)
        {
            TempData["ErrorMessage"] = "Wystąpił błąd podczas ładowania danych analitycznych panelu kontrolnego.";
        }

        var viewModel = new DashboardViewModel
        {
            DateFrom = from,
            DateTo = to,
            ActivePreset = activePreset,
            Kpis = kpisResult.IsSuccess
                ? kpisResult.Value
                : new FoodBeverageCostKpiDto(from, to, 0m, 0m, null, 0m, 0m, null, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m),
            CostSummary = costSummaryResult.IsSuccess ? costSummaryResult.Value : [],
            MonthlyTrend = trendResult.IsSuccess ? trendResult.Value : [],
            Liabilities = liabilitiesResult.IsSuccess
                ? liabilitiesResult.Value
                : new UpcomingLiabilitiesDto(
                    PolishTimeHelper.GetToday(_timeProvider),
                    0m, 0, 0m, 0, 0m, 0, [], [], []),
            PriceAlerts = alertsResult.IsSuccess ? alertsResult.Value : []
        };

        return View(viewModel);
    }

    private (DateOnly From, DateOnly To, string ActivePreset) ResolveDateWindow(
        string? preset,
        DateOnly? dateFrom,
        DateOnly? dateTo)
    {
        var today = PolishTimeHelper.GetToday(_timeProvider);

        if (!string.IsNullOrWhiteSpace(preset))
        {
            switch (preset.Trim().ToLowerInvariant())
            {
                case "30d":
                    return (today.AddDays(-29), today, "30d");
                case "current-month":
                    return (new DateOnly(today.Year, today.Month, 1), today, "current-month");
                case "previous-month":
                    var prevStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
                    return (prevStart, prevStart.AddMonths(1).AddDays(-1), "previous-month");
                case "90d":
                    return (today.AddDays(-89), today, "90d");
            }
        }

        if (dateFrom.HasValue || dateTo.HasValue)
        {
            var to = dateTo ?? today;
            var from = dateFrom ?? to.AddDays(-29);
            if (from > to)
            {
                (from, to) = (to, from);
            }

            return (from, to, ResolveMatchingPresetName(today, from, to));
        }

        return (today.AddDays(-29), today, "30d");
    }

    private static string ResolveMatchingPresetName(DateOnly today, DateOnly from, DateOnly to)
    {
        if (from == today.AddDays(-29) && to == today)
        {
            return "30d";
        }

        if (from == new DateOnly(today.Year, today.Month, 1) && to == today)
        {
            return "current-month";
        }

        var prevStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        if (from == prevStart && to == prevStart.AddMonths(1).AddDays(-1))
        {
            return "previous-month";
        }

        if (from == today.AddDays(-89) && to == today)
        {
            return "90d";
        }

        return "custom";
    }
}
