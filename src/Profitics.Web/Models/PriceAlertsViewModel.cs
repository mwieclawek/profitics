using Profitics.Application.Common.Models;

namespace Profitics.Web.Models;

public sealed class PriceAlertsViewModel
{
    public required DateOnly DateFrom { get; init; }

    public required DateOnly DateTo { get; init; }

    public required decimal ThresholdPercent { get; init; }

    public required IReadOnlyList<PriceDriftAlertDto> Alerts { get; init; }
}
