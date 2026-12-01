using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Interfaces;

public interface IGoPosCsvImporter
{
    Result<ParsedSalesCsvDto> Parse(byte[] csvBytes, GoPosColumnMapping? columnMapping = null);
}

public interface ISalesCategoryResolver
{
    SalesCategory Resolve(
        string normalizedProductName,
        SalesCategory? explicitCsvCategory,
        IReadOnlyList<SalesProductRule> activeRules);
}

public interface IAnalyticsReadRepository
{
    Task<IReadOnlyList<CostCategorySummaryDto>> GetCostSummaryByCategoryAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default);

    Task<FoodBeverageCostKpiDto> GetFoodAndBeverageCostKpisAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MonthlyCostTrendPointDto>> GetMonthlyCostTrendAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PriceDriftAlertDto>> GetPriceDriftAlertsAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        decimal thresholdPercent = 5.00m,
        CancellationToken cancellationToken = default);
}
