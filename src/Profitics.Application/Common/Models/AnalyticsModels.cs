namespace Profitics.Application.Common.Models;

public sealed record CostCategorySummaryDto(
    int CategoryId,
    string CategoryCode,
    string CategoryName,
    int InvoiceCount,
    decimal TotalNet,
    decimal TotalVat,
    decimal TotalGross,
    decimal SharePercent);

public sealed record FoodBeverageCostKpiDto(
    DateOnly DateFrom,
    DateOnly DateTo,
    decimal KitchenCostsNet,
    decimal KitchenSalesNet,
    decimal? FoodCostPercent,
    decimal BarCostsNet,
    decimal BarSalesNet,
    decimal? BeverageCostPercent,
    decimal TotalCostsNet,
    decimal PackagingSalesNet,
    decimal ExcludedSalesNet,
    decimal UnmappedSalesNet,
    decimal TotalEligibleSalesNet,
    decimal TotalDiscountAmount,
    decimal TotalTheoreticalPosCost,
    decimal ActualKitchenAndBarCostNet,
    decimal CostVarianceAmount);

public sealed record MonthlyCostTrendPointDto(
    int Year,
    int Month,
    string Label,
    decimal KitchenCostsNet,
    decimal KitchenSalesNet,
    decimal? FoodCostPercent,
    decimal BarCostsNet,
    decimal BarSalesNet,
    decimal? BeverageCostPercent);

public sealed record PriceDriftAlertDto(
    Guid InvoiceId,
    string InvoiceNumber,
    string SupplierNip,
    string SupplierName,
    DateOnly IssueDate,
    string PreviousInvoiceNumber,
    DateOnly PreviousIssueDate,
    string ProductName,
    string UnitOfMeasure,
    decimal PreviousUnitNetPrice,
    decimal CurrentUnitNetPrice,
    decimal PriceChangePercent);
