using Profitics.Application.Common.Models;

namespace Profitics.Web.Models;

public sealed class DashboardViewModel
{
    public required DateOnly DateFrom { get; init; }

    public required DateOnly DateTo { get; init; }

    public required string ActivePreset { get; init; }

    public required FoodBeverageCostKpiDto Kpis { get; init; }

    public required IReadOnlyList<CostCategorySummaryDto> CostSummary { get; init; }

    public required IReadOnlyList<MonthlyCostTrendPointDto> MonthlyTrend { get; init; }

    public required UpcomingLiabilitiesDto Liabilities { get; init; }

    public required IReadOnlyList<PriceDriftAlertDto> PriceAlerts { get; init; }
}

public sealed record LiabilitiesTableViewModel(
    IReadOnlyList<LiabilityItemDto> Items,
    string EmptyMessage);

