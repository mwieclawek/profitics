using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Logging;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Infrastructure.Persistence;

namespace Profitics.Infrastructure.Analytics;

/// <summary>
/// Dapper read-only repository executing parameterized T-SQL analytical queries
/// against <c>CostCategories</c>, <c>Invoices</c>, <c>InvoiceLines</c>, and <c>SalesRecords</c>,
/// with Polly transient retry support for Azure SQL Serverless auto-resume.
/// </summary>
public sealed class AnalyticsReadRepository : IAnalyticsReadRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    private readonly ILogger<AnalyticsReadRepository>? _logger;

    static AnalyticsReadRepository()
    {
        SqlDateOnlyTypeHandler.Register();
    }

    public AnalyticsReadRepository(
        ISqlConnectionFactory connectionFactory,
        ILogger<AnalyticsReadRepository>? logger = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _logger = logger;
    }

    private async Task<T> ExecuteWithRetryAsync<T>(
        string operationName,
        Func<System.Data.IDbConnection, CancellationToken, Task<T>> query,
        CancellationToken cancellationToken)
    {
        return await SqlTransientRetryHelper.ExecuteAsync(
            async ct =>
            {
                using var connection = _connectionFactory.CreateConnection();
                if (connection is DbConnection dbConnection)
                {
                    await dbConnection.OpenAsync(ct);
                }
                else
                {
                    connection.Open();
                }

                return await query(connection, ct);
            },
            _logger,
            operationName,
            cancellationToken);
    }

    public async Task<IReadOnlyList<CostCategorySummaryDto>> GetCostSummaryByCategoryAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH CategoryTotals AS (
                SELECT
                    c.Id AS CategoryId,
                    c.Code AS CategoryCode,
                    c.Name AS CategoryName,
                    c.DisplayOrder,
                    COUNT(i.Id) AS InvoiceCount,
                    COALESCE(SUM(i.TotalNet), 0.00) AS TotalNet,
                    COALESCE(SUM(i.TotalVat), 0.00) AS TotalVat,
                    COALESCE(SUM(i.TotalGross), 0.00) AS TotalGross
                FROM dbo.CostCategories c
                LEFT JOIN dbo.Invoices i
                    ON i.CategoryId = c.Id
                    AND i.IssueDate >= @DateFrom
                    AND i.IssueDate <= @DateTo
                GROUP BY c.Id, c.Code, c.Name, c.DisplayOrder
            )
            SELECT
                CategoryId,
                CategoryCode,
                CategoryName,
                InvoiceCount,
                TotalNet,
                TotalVat,
                TotalGross,
                CASE
                    WHEN SUM(TotalNet) OVER () = 0 THEN CAST(0.00 AS DECIMAL(5,2))
                    ELSE CAST(ROUND((TotalNet * 100.0) / SUM(TotalNet) OVER (), 2) AS DECIMAL(5,2))
                END AS SharePercent
            FROM CategoryTotals
            WHERE InvoiceCount > 0 OR CategoryCode <> 'UNASSIGNED'
            ORDER BY DisplayOrder ASC;
            """;

        return await ExecuteWithRetryAsync(
            nameof(GetCostSummaryByCategoryAsync),
            async (connection, ct) =>
            {
                var command = new CommandDefinition(
                    sql,
                    new { DateFrom = dateFrom, DateTo = dateTo },
                    cancellationToken: ct);

                var rows = await connection.QueryAsync<CostCategorySummaryDto>(command);
                return (IReadOnlyList<CostCategorySummaryDto>)rows.AsList();
            },
            cancellationToken);
    }

    public async Task<FoodBeverageCostKpiDto> GetFoodAndBeverageCostKpisAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH CostAgg AS (
                SELECT
                    COALESCE(SUM(CASE WHEN c.SalesGroupCorrelation = 1 THEN i.TotalNet ELSE 0.00 END), 0.00) AS KitchenCostsNet,
                    COALESCE(SUM(CASE WHEN c.SalesGroupCorrelation = 2 THEN i.TotalNet ELSE 0.00 END), 0.00) AS BarCostsNet,
                    COALESCE(SUM(i.TotalNet), 0.00) AS TotalCostsNet
                FROM dbo.Invoices i
                INNER JOIN dbo.CostCategories c ON c.Id = i.CategoryId
                WHERE i.IssueDate >= @DateFrom AND i.IssueDate <= @DateTo
            ),
            SalesAgg AS (
                SELECT
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 1 THEN s.NetSales ELSE 0.00 END), 0.00) AS KitchenSalesNet,
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 2 THEN s.NetSales ELSE 0.00 END), 0.00) AS BarSalesNet,
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 3 THEN s.NetSales ELSE 0.00 END), 0.00) AS PackagingSalesNet,
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 4 THEN s.NetSales ELSE 0.00 END), 0.00) AS ExcludedSalesNet,
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 0 THEN s.NetSales ELSE 0.00 END), 0.00) AS UnmappedSalesNet,
                    COALESCE(SUM(CASE WHEN s.SalesCategory <> 4 THEN s.NetSales ELSE 0.00 END), 0.00) AS TotalEligibleSalesNet,
                    COALESCE(SUM(s.DiscountAmount), 0.00) AS TotalDiscountAmount,
                    COALESCE(SUM(s.TheoreticalCost), 0.00) AS TotalTheoreticalPosCost
                FROM dbo.SalesRecords s
                WHERE s.SaleDate >= @DateFrom AND s.SaleDate <= @DateTo
            )
            SELECT
                c.KitchenCostsNet,
                s.KitchenSalesNet,
                CAST(ROUND((c.KitchenCostsNet * 100.0) / NULLIF(s.KitchenSalesNet, 0), 2) AS DECIMAL(18,2)) AS FoodCostPercent,
                c.BarCostsNet,
                s.BarSalesNet,
                CAST(ROUND((c.BarCostsNet * 100.0) / NULLIF(s.BarSalesNet, 0), 2) AS DECIMAL(18,2)) AS BeverageCostPercent,
                c.TotalCostsNet,
                s.PackagingSalesNet,
                s.ExcludedSalesNet,
                s.UnmappedSalesNet,
                s.TotalEligibleSalesNet,
                s.TotalDiscountAmount,
                s.TotalTheoreticalPosCost,
                (c.KitchenCostsNet + c.BarCostsNet) AS ActualKitchenAndBarCostNet,
                (c.KitchenCostsNet + c.BarCostsNet) - s.TotalTheoreticalPosCost AS CostVarianceAmount
            FROM CostAgg c
            CROSS JOIN SalesAgg s;
            """;

        var row = await ExecuteWithRetryAsync(
            nameof(GetFoodAndBeverageCostKpisAsync),
            (connection, ct) =>
            {
                var command = new CommandDefinition(
                    sql,
                    new { DateFrom = dateFrom, DateTo = dateTo },
                    cancellationToken: ct);

                return connection.QuerySingleAsync<FoodBeverageCostKpiRow>(command);
            },
            cancellationToken);

        return new FoodBeverageCostKpiDto(
            dateFrom,
            dateTo,
            row.KitchenCostsNet,
            row.KitchenSalesNet,
            row.FoodCostPercent,
            row.BarCostsNet,
            row.BarSalesNet,
            row.BeverageCostPercent,
            row.TotalCostsNet,
            row.PackagingSalesNet,
            row.ExcludedSalesNet,
            row.UnmappedSalesNet,
            row.TotalEligibleSalesNet,
            row.TotalDiscountAmount,
            row.TotalTheoreticalPosCost,
            row.ActualKitchenAndBarCostNet,
            row.CostVarianceAmount);
    }

    public async Task<IReadOnlyList<MonthlyCostTrendPointDto>> GetMonthlyCostTrendAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH MonthlyCosts AS (
                SELECT
                    YEAR(i.IssueDate) AS [Year],
                    MONTH(i.IssueDate) AS [Month],
                    COALESCE(SUM(CASE WHEN c.SalesGroupCorrelation = 1 THEN i.TotalNet ELSE 0.00 END), 0.00) AS KitchenCostsNet,
                    COALESCE(SUM(CASE WHEN c.SalesGroupCorrelation = 2 THEN i.TotalNet ELSE 0.00 END), 0.00) AS BarCostsNet
                FROM dbo.Invoices i
                INNER JOIN dbo.CostCategories c ON c.Id = i.CategoryId
                WHERE i.IssueDate >= @DateFrom AND i.IssueDate <= @DateTo
                GROUP BY YEAR(i.IssueDate), MONTH(i.IssueDate)
            ),
            MonthlySales AS (
                SELECT
                    YEAR(s.SaleDate) AS [Year],
                    MONTH(s.SaleDate) AS [Month],
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 1 THEN s.NetSales ELSE 0.00 END), 0.00) AS KitchenSalesNet,
                    COALESCE(SUM(CASE WHEN s.SalesCategory = 2 THEN s.NetSales ELSE 0.00 END), 0.00) AS BarSalesNet
                FROM dbo.SalesRecords s
                WHERE s.SaleDate >= @DateFrom AND s.SaleDate <= @DateTo
                GROUP BY YEAR(s.SaleDate), MONTH(s.SaleDate)
            ),
            Combined AS (
                SELECT
                    COALESCE(mc.[Year], ms.[Year]) AS [Year],
                    COALESCE(mc.[Month], ms.[Month]) AS [Month],
                    COALESCE(mc.KitchenCostsNet, 0.00) AS KitchenCostsNet,
                    COALESCE(ms.KitchenSalesNet, 0.00) AS KitchenSalesNet,
                    COALESCE(mc.BarCostsNet, 0.00) AS BarCostsNet,
                    COALESCE(ms.BarSalesNet, 0.00) AS BarSalesNet
                FROM MonthlyCosts mc
                FULL OUTER JOIN MonthlySales ms
                    ON mc.[Year] = ms.[Year] AND mc.[Month] = ms.[Month]
            )
            SELECT
                [Year],
                [Month],
                FORMAT(DATEFROMPARTS([Year], [Month], 1), 'yyyy-MM', 'en-US') AS [Label],
                KitchenCostsNet,
                KitchenSalesNet,
                CAST(ROUND((KitchenCostsNet * 100.0) / NULLIF(KitchenSalesNet, 0), 2) AS DECIMAL(18,2)) AS FoodCostPercent,
                BarCostsNet,
                BarSalesNet,
                CAST(ROUND((BarCostsNet * 100.0) / NULLIF(BarSalesNet, 0), 2) AS DECIMAL(18,2)) AS BeverageCostPercent
            FROM Combined
            ORDER BY [Year] ASC, [Month] ASC;
            """;

        return await ExecuteWithRetryAsync(
            nameof(GetMonthlyCostTrendAsync),
            async (connection, ct) =>
            {
                var command = new CommandDefinition(
                    sql,
                    new { DateFrom = dateFrom, DateTo = dateTo },
                    cancellationToken: ct);

                var rows = await connection.QueryAsync<MonthlyCostTrendPointDto>(command);
                return (IReadOnlyList<MonthlyCostTrendPointDto>)rows.AsList();
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<PriceDriftAlertDto>> GetPriceDriftAlertsAsync(
        DateOnly dateFrom,
        DateOnly dateTo,
        decimal thresholdPercent = 5.00m,
        CancellationToken cancellationToken = default)
    {
        // LAG() runs in PriceHistory BEFORE @DateFrom/@DateTo filtering so cross-month price hikes
        // relative to earlier invoices are always detected.
        const string sql = """
            WITH PriceHistory AS (
                SELECT
                    i.Id AS InvoiceId,
                    i.InvoiceNumber,
                    i.SupplierNip,
                    i.SupplierName,
                    i.IssueDate,
                    il.ProductName,
                    il.NormalizedProductName,
                    il.UnitOfMeasure,
                    il.UnitNetPrice AS CurrentUnitNetPrice,
                    LAG(il.UnitNetPrice) OVER (
                        PARTITION BY i.SupplierNip, il.NormalizedProductName, il.UnitOfMeasure
                        ORDER BY i.IssueDate ASC, i.ImportedAtUtc ASC, il.LineNumber ASC
                    ) AS PreviousUnitNetPrice,
                    LAG(i.IssueDate) OVER (
                        PARTITION BY i.SupplierNip, il.NormalizedProductName, il.UnitOfMeasure
                        ORDER BY i.IssueDate ASC, i.ImportedAtUtc ASC, il.LineNumber ASC
                    ) AS PreviousIssueDate,
                    LAG(i.InvoiceNumber) OVER (
                        PARTITION BY i.SupplierNip, il.NormalizedProductName, il.UnitOfMeasure
                        ORDER BY i.IssueDate ASC, i.ImportedAtUtc ASC, il.LineNumber ASC
                    ) AS PreviousInvoiceNumber
                FROM dbo.InvoiceLines il
                INNER JOIN dbo.Invoices i ON i.Id = il.InvoiceId
                WHERE il.UnitNetPrice > 0
                  AND i.SupplierNip IS NOT NULL
            )
            SELECT
                InvoiceId,
                InvoiceNumber,
                SupplierNip,
                SupplierName,
                IssueDate,
                PreviousInvoiceNumber,
                PreviousIssueDate,
                ProductName,
                UnitOfMeasure,
                PreviousUnitNetPrice,
                CurrentUnitNetPrice,
                CAST(ROUND(((CurrentUnitNetPrice - PreviousUnitNetPrice) / PreviousUnitNetPrice) * 100.0, 2) AS DECIMAL(18,2)) AS PriceChangePercent
            FROM PriceHistory
            WHERE PreviousUnitNetPrice IS NOT NULL
              AND PreviousUnitNetPrice > 0
              AND IssueDate >= @DateFrom
              AND IssueDate <= @DateTo
              AND ((CurrentUnitNetPrice - PreviousUnitNetPrice) / PreviousUnitNetPrice) * 100.0 > @ThresholdPercent
            ORDER BY PriceChangePercent DESC, IssueDate DESC;
            """;

        return await ExecuteWithRetryAsync(
            nameof(GetPriceDriftAlertsAsync),
            async (connection, ct) =>
            {
                var command = new CommandDefinition(
                    sql,
                    new { DateFrom = dateFrom, DateTo = dateTo, ThresholdPercent = thresholdPercent },
                    cancellationToken: ct);

                var rows = await connection.QueryAsync<PriceDriftAlertDto>(command);
                return (IReadOnlyList<PriceDriftAlertDto>)rows.AsList();
            },
            cancellationToken);
    }

    private sealed class FoodBeverageCostKpiRow
    {
        public decimal KitchenCostsNet { get; init; }
        public decimal KitchenSalesNet { get; init; }
        public decimal? FoodCostPercent { get; init; }
        public decimal BarCostsNet { get; init; }
        public decimal BarSalesNet { get; init; }
        public decimal? BeverageCostPercent { get; init; }
        public decimal TotalCostsNet { get; init; }
        public decimal PackagingSalesNet { get; init; }
        public decimal ExcludedSalesNet { get; init; }
        public decimal UnmappedSalesNet { get; init; }
        public decimal TotalEligibleSalesNet { get; init; }
        public decimal TotalDiscountAmount { get; init; }
        public decimal TotalTheoreticalPosCost { get; init; }
        public decimal ActualKitchenAndBarCostNet { get; init; }
        public decimal CostVarianceAmount { get; init; }
    }
}
