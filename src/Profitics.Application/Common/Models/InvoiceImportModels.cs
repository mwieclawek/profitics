using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Models;

public sealed record ParsedInvoiceLineDto(
    int LineNumber,
    string ProductName,
    string UnitOfMeasure,
    decimal Quantity,
    decimal UnitNetPrice,
    decimal NetAmount,
    string VatRateCode,
    decimal VatAmount,
    decimal GrossAmount);

public sealed record ParsedInvoiceDto(
    string SchemaVersion,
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
    bool IsInitiallyPaid,
    IReadOnlyList<ParsedInvoiceLineDto> Lines);

public sealed record KsefFetchedInvoiceDto(
    string KsefNumber,
    DateTime InvoicingTimestampUtc,
    byte[] RawXmlBytes);

public sealed record ImportInvoiceResultDto(
    Guid InvoiceId,
    string InvoiceNumber,
    string? KsefNumber,
    string XmlSha256Hash,
    int CategoryId,
    string CategoryName,
    CategorizationSource CategorizationSource,
    PaymentStatus PaymentStatus,
    decimal TotalGross,
    string RawXmlBlobPath);

public sealed record BatchImportItemFailureDto(
    string FileName,
    string ErrorCode,
    string ErrorMessage,
    bool IsDuplicate);

public sealed record BatchImportInvoicesResultDto(
    int TotalFiles,
    int ImportedCount,
    int SkippedDuplicateCount,
    int FailedCount,
    IReadOnlyList<ImportInvoiceResultDto> ImportedInvoices,
    IReadOnlyList<BatchImportItemFailureDto> Failures);

public sealed record KsefSyncResultDto(
    Guid SyncLogId,
    SyncStatus Status,
    int FetchedCount,
    int ImportedCount,
    int SkippedDuplicateCount,
    int FailedCount,
    string? ErrorMessage);

public sealed record KsefSyncLogDto(
    Guid Id,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    SyncStatus Status,
    int FetchedCount,
    int ImportedCount,
    int SkippedDuplicateCount,
    string? ErrorMessage);
