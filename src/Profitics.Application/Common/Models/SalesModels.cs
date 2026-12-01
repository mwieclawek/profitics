using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Models;

public sealed record GoPosColumnMapping(
    string? SaleDateColumn = null,
    string? ReceiptNumberColumn = null,
    string? ProductNameColumn = null,
    string? QuantityColumn = null,
    string? GrossSalesColumn = null,
    string? NetSalesColumn = null,
    string? DiscountAmountColumn = null,
    string? GrossWithoutDiscountColumn = null,
    string? PosProfitColumn = null,
    string? TheoreticalCostColumn = null,
    string? SalesCategoryColumn = null);

public sealed record ParsedSalesRowDto(
    DateOnly SaleDate,
    string ReceiptNumber,
    string ProductName,
    string NormalizedProductName,
    decimal Quantity,
    decimal GrossSales,
    decimal NetSales,
    decimal DiscountAmount,
    decimal GrossWithoutDiscount,
    decimal PosProfit,
    decimal TheoreticalCost,
    SalesCategory? ExplicitCsvCategory);

public sealed record ParsedSalesCsvDto(
    string CsvSha256Hash,
    DateOnly DateFrom,
    DateOnly DateTo,
    IReadOnlyList<ParsedSalesRowDto> Rows);

public sealed record ImportSalesResultDto(
    Guid BatchId,
    string FileName,
    string CsvSha256Hash,
    string RawCsvBlobPath,
    DateOnly DateFrom,
    DateOnly DateTo,
    int TotalRowsParsed,
    int InsertedCount,
    int UpdatedCount,
    int UnmappedProductCount);

public sealed record SalesProductRuleDto(
    Guid Id,
    SalesRuleMatchType MatchType,
    string Pattern,
    SalesCategory TargetSalesCategory,
    int Priority,
    bool IsActive,
    DateTime CreatedAtUtc);

public sealed record UnmappedProductDto(
    string ProductName,
    string NormalizedProductName,
    int OccurrenceCount,
    decimal TotalNetSales);

public sealed record SalesImportBatchDto(
    Guid Id,
    string FileName,
    DateOnly DateFrom,
    DateOnly DateTo,
    int RowCount,
    DateTime ImportedAtUtc);
