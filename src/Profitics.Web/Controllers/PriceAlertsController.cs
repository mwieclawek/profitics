using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Controllers;

/// <summary>
/// Displays supplier unit-price drift alerts exceeding a configurable percentage threshold.
/// </summary>
public sealed class PriceAlertsController : Controller
{
    private readonly TimeProvider _timeProvider;
    private readonly IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>> _alertsHandler;

    public PriceAlertsController(
        TimeProvider timeProvider,
        IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>> alertsHandler)
    {
        _timeProvider = timeProvider;
        _alertsHandler = alertsHandler;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        DateOnly? dateFrom = null,
        DateOnly? dateTo = null,
        string? thresholdPercent = null,
        CancellationToken cancellationToken = default)
    {
        var today = PolishTimeHelper.GetToday(_timeProvider);
        var to = dateTo ?? today;
        var from = dateFrom ?? to.AddDays(-29);
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var threshold = 5.00m;
        if (!string.IsNullOrWhiteSpace(thresholdPercent))
        {
            if (PolishUiFormatter.TryParseDecimalFlexible(thresholdPercent, out var parsed) && parsed >= 0m && parsed <= 1000m)
            {
                threshold = decimal.Round(parsed, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                TempData["WarningMessage"] = "Nieprawidłowa wartość progu wzrostu ceny — zastosowano domyślny próg 5,00%.";
            }
        }

        var result = await _alertsHandler.HandleAsync(
            new GetPriceDriftAlertsQuery(from, to, threshold),
            cancellationToken);

        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Błąd odczytu alertów cenowych: {result.Error.Message}";
        }

        var viewModel = new PriceAlertsViewModel
        {
            DateFrom = from,
            DateTo = to,
            ThresholdPercent = threshold,
            Alerts = result.IsSuccess ? result.Value : []
        };

        return View(viewModel);
    }
}
