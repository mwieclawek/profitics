using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Requests;

public sealed record ImportGoPosCsvCommand(
    string FileName,
    byte[] CsvBytes,
    GoPosColumnMapping? ColumnMapping = null) : ICommand<ImportSalesResultDto>;

public sealed record GetSalesProductRulesQuery(bool ActiveOnly = false) : IQuery<IReadOnlyList<SalesProductRuleDto>>;

public sealed record GetUnmappedSalesProductsQuery() : IQuery<IReadOnlyList<UnmappedProductDto>>;

public sealed record GetSalesImportBatchesQuery(int Take = 20) : IQuery<IReadOnlyList<SalesImportBatchDto>>;

public sealed record UpsertSalesProductRuleCommand(
    SalesRuleMatchType MatchType,
    string Pattern,
    SalesCategory TargetSalesCategory,
    int Priority = 100) : ICommand<SalesProductRuleDto>;

public sealed record DeleteSalesProductRuleCommand(Guid RuleId) : ICommand<UnitValue>;

public sealed record GetCostSummaryQuery(DateOnly DateFrom, DateOnly DateTo) : IQuery<IReadOnlyList<CostCategorySummaryDto>>;

public sealed record GetFoodBeverageCostQuery(DateOnly DateFrom, DateOnly DateTo) : IQuery<FoodBeverageCostKpiDto>;

public sealed record GetMonthlyCostTrendQuery(int Months = 4) : IQuery<IReadOnlyList<MonthlyCostTrendPointDto>>;

public sealed record GetPriceDriftAlertsQuery(
    DateOnly DateFrom,
    DateOnly DateTo,
    decimal ThresholdPercent = 5.00m) : IQuery<IReadOnlyList<PriceDriftAlertDto>>;
