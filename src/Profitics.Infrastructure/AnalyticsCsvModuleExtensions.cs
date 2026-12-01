using Profitics.Application.Analytics;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Sales;
using Profitics.Domain.Common;
using Profitics.Infrastructure.Analytics;
using Profitics.Infrastructure.Csv;
using Profitics.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Profitics.Infrastructure;

/// <summary>
/// Dependency injection registration extensions for the GoPOS CSV import and Dapper analytics module.
/// </summary>
public static class AnalyticsCsvModuleExtensions
{
    public static IServiceCollection AddAnalyticsCsvModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        SqlDateOnlyTypeHandler.Register();

        // Dapper & CSV infrastructure
        services.AddSingleton<ISqlConnectionFactory, DapperSqlConnectionFactory>();
        services.AddScoped<IAnalyticsReadRepository, AnalyticsReadRepository>();
        services.AddSingleton<IGoPosCsvImporter, GoPosCsvImporter>();
        services.AddScoped<ISalesRepository, SalesRepository>();
        services.AddSingleton<ISalesCategoryResolver, SalesCategoryResolver>();

        // Sales handlers (6)
        services.AddScoped<ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>, ImportGoPosCsvCommandHandler>();
        services.AddScoped<IQueryHandler<GetSalesProductRulesQuery, IReadOnlyList<SalesProductRuleDto>>, GetSalesProductRulesQueryHandler>();
        services.AddScoped<IQueryHandler<GetUnmappedSalesProductsQuery, IReadOnlyList<UnmappedProductDto>>, GetUnmappedSalesProductsQueryHandler>();
        services.AddScoped<IQueryHandler<GetSalesImportBatchesQuery, IReadOnlyList<SalesImportBatchDto>>, GetSalesImportBatchesQueryHandler>();
        services.AddScoped<ICommandHandler<UpsertSalesProductRuleCommand, SalesProductRuleDto>, UpsertSalesProductRuleCommandHandler>();
        services.AddScoped<ICommandHandler<DeleteSalesProductRuleCommand, UnitValue>, DeleteSalesProductRuleCommandHandler>();

        // Analytics query handlers (4)
        services.AddScoped<IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>>, GetCostSummaryQueryHandler>();
        services.AddScoped<IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto>, GetFoodBeverageCostQueryHandler>();
        services.AddScoped<IQueryHandler<GetMonthlyCostTrendQuery, IReadOnlyList<MonthlyCostTrendPointDto>>, GetMonthlyCostTrendQueryHandler>();
        services.AddScoped<IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>>, GetPriceDriftAlertsQueryHandler>();

        return services;
    }
}
