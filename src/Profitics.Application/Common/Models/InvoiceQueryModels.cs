using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Models;

public sealed record InvoiceSummaryDto(
    Guid Id,
    string? KsefNumber,
    string InvoiceNumber,
    string SupplierNip,
    string SupplierName,
    DateOnly IssueDate,
    DateOnly DueDate,
    bool IsDueDateEstimated,
    string Currency,
    decimal TotalNet,
    decimal TotalVat,
    decimal TotalGross,
    decimal PaidAmount,
    decimal RemainingAmount,
    PaymentStatus PaymentStatus,
    int CategoryId,
    string CategoryName,
    CategorizationSource CategorizationSource,
    IngestionSource IngestionSource,
    int LineCount);

public sealed record InvoiceLineDto(
    Guid Id,
    int LineNumber,
    string ProductName,
    string NormalizedProductName,
    string UnitOfMeasure,
    decimal Quantity,
    decimal UnitNetPrice,
    decimal NetAmount,
    string VatRateCode,
    decimal VatAmount,
    decimal GrossAmount);

public sealed record InvoiceDetailDto(
    Guid Id,
    string? KsefNumber,
    string XmlSha256Hash,
    string InvoiceNumber,
    string SupplierNip,
    string SupplierName,
    string? BuyerNip,
    DateOnly IssueDate,
    DateOnly? SaleDate,
    DateOnly DueDate,
    bool IsDueDateEstimated,
    string Currency,
    decimal TotalNet,
    decimal TotalVat,
    decimal TotalGross,
    decimal PaidAmount,
    decimal RemainingAmount,
    DateTime? PaidAtUtc,
    PaymentStatus PaymentStatus,
    int CategoryId,
    string CategoryName,
    CategorizationSource CategorizationSource,
    IngestionSource IngestionSource,
    string RawXmlBlobPath,
    DateTime ImportedAtUtc,
    IReadOnlyList<InvoiceLineDto> Lines);

public sealed record LiabilityItemDto(
    Guid InvoiceId,
    string InvoiceNumber,
    string SupplierName,
    string SupplierNip,
    DateOnly DueDate,
    int DaysUntilDue,
    decimal TotalGross,
    decimal PaidAmount,
    decimal RemainingAmount,
    PaymentStatus PaymentStatus,
    string CategoryName);

public sealed record UpcomingLiabilitiesDto(
    DateOnly ReferenceDate,
    decimal OverdueTotal,
    int OverdueCount,
    decimal DueWithin7DaysTotal,
    int DueWithin7DaysCount,
    decimal DueWithin14DaysTotal,
    int DueWithin14DaysCount,
    IReadOnlyList<LiabilityItemDto> OverdueItems,
    IReadOnlyList<LiabilityItemDto> DueWithin7DaysItems,
    IReadOnlyList<LiabilityItemDto> DueWithin14DaysItems);
