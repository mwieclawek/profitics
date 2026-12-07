using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Requests;

public sealed record LoginCommand(string Email, string Password) : ICommand<AuthenticatedUserDto>;

public sealed record ChangePasswordCommand(
    Guid UserId,
    string CurrentPassword,
    string NewPassword) : ICommand<UnitValue>;

public sealed record GetKsefConfigurationQuery() : IQuery<KsefConfigurationDto>;

public sealed record SaveKsefConfigurationCommand(
    string CompanyNip,
    KsefEnvironment Environment,
    KsefAuthMode AuthMode,
    string? PlaintextToken,
    byte[]? CertificateBytes,
    string? CertificateFileName,
    string? CertificatePassword,
    bool AutoSyncEnabled,
    int SyncIntervalMinutes) : ICommand<KsefConfigurationDto>;

public sealed record TestKsefConnectionCommand() : ICommand<KsefConnectionTestResultDto>;

public sealed record CreateManualExpenseCommand(
    string InvoiceNumber,
    string? SupplierNip,
    string SupplierName,
    DateOnly IssueDate,
    DateOnly DueDate,
    string Currency,
    decimal TotalNet,
    decimal TotalGross,
    int CategoryId,
    bool IsPaid,
    PaymentMethod? PaymentMethod,
    string? AttachmentFileName,
    byte[]? AttachmentBytes,
    string? AttachmentContentType) : ICommand<ImportInvoiceResultDto>;

public sealed record ExportInvoicesCsvQuery(
    PaymentStatus? Status = null,
    int? CategoryId = null,
    string? SearchTerm = null,
    DateOnly? DateFrom = null,
    DateOnly? DateTo = null) : IQuery<FileExportDto>;

public sealed record GenerateInvoicePdfQuery(Guid InvoiceId) : IQuery<FileExportDto>;
