using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;

namespace Profitics.Application.Invoices.Manual;

/// <summary>
/// Creates a manual non-KSeF expense in <c>dbo.Invoices</c>, optionally storing an attachment in Blob Storage.
/// </summary>
public sealed class CreateManualExpenseCommandHandler
    : ICommandHandler<CreateManualExpenseCommand, ImportInvoiceResultDto>
{
    public const int MaxAttachmentSizeBytes = CreateManualExpenseCommandValidator.MaxAttachmentSizeBytes;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf",
        ".jpg",
        ".jpeg",
        ".png"
    };

    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IBlobStorageService _blobStorageService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public CreateManualExpenseCommandHandler(
        IInvoiceRepository invoiceRepository,
        IBlobStorageService blobStorageService,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _blobStorageService = blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<ImportInvoiceResultDto>> HandleAsync(
        CreateManualExpenseCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var categoryExists = await _invoiceRepository.CategoryExistsAsync(command.CategoryId, cancellationToken);
        if (!categoryExists)
        {
            return DomainErrors.Categorization.CategoryNotFound(command.CategoryId);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var today = PolishTimeHelper.GetToday(_timeProvider);

        string? attachmentBlobPath = null;
        if (command.AttachmentBytes is { Length: > 0 })
        {
            if (command.AttachmentBytes.Length > MaxAttachmentSizeBytes)
            {
                return new Error(
                    "Invoice.AttachmentTooLarge",
                    $"Załącznik przekracza maksymalny rozmiar {MaxAttachmentSizeBytes / (1024 * 1024)} MB.",
                    ErrorType.Validation);
            }

            var extension = ResolveExtension(command.AttachmentFileName, command.AttachmentContentType);
            if (!AllowedExtensions.Contains(extension))
            {
                return new Error(
                    "Invoice.UnsupportedAttachmentExtension",
                    "Dozwolone formaty załącznika to: .pdf, .jpg, .jpeg, .png.",
                    ErrorType.Validation);
            }

            // Validate domain invariants before uploading to Blob Storage so invalid commands leave no orphan blobs.
            var validationDraft = Invoice.CreateManualExpense(
                command.InvoiceNumber,
                command.SupplierNip,
                command.SupplierName,
                command.IssueDate,
                command.DueDate,
                command.Currency,
                command.TotalNet,
                command.TotalGross,
                command.CategoryId,
                command.IsPaid,
                command.PaymentMethod,
                null,
                null,
                utcNow,
                today);

            if (validationDraft.IsFailure)
            {
                return validationDraft.Error;
            }

            var deterministicPath = $"{command.IssueDate:yyyy}/{command.IssueDate:MM}/{Guid.NewGuid():N}{extension}";
            var contentType = string.IsNullOrWhiteSpace(command.AttachmentContentType)
                ? ResolveContentType(extension)
                : command.AttachmentContentType.Trim();

            var uploadResult = await _blobStorageService.UploadAsync(
                BlobContainers.ManualAttachments,
                deterministicPath,
                command.AttachmentBytes,
                contentType,
                cancellationToken);

            if (uploadResult.IsFailure)
            {
                return uploadResult.Error;
            }

            attachmentBlobPath = uploadResult.Value;
        }

        var invoiceResult = Invoice.CreateManualExpense(
            command.InvoiceNumber,
            command.SupplierNip,
            command.SupplierName,
            command.IssueDate,
            command.DueDate,
            command.Currency,
            command.TotalNet,
            command.TotalGross,
            command.CategoryId,
            command.IsPaid,
            command.PaymentMethod,
            attachmentBlobPath,
            command.AttachmentFileName,
            utcNow,
            today);

        if (invoiceResult.IsFailure)
        {
            return invoiceResult.Error;
        }

        var invoice = invoiceResult.Value;
        await _invoiceRepository.AddAsync(invoice, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var categoryName = await _invoiceRepository.GetCategoryNameAsync(invoice.CategoryId, cancellationToken);

        return new ImportInvoiceResultDto(
            invoice.Id,
            invoice.InvoiceNumber.Value,
            invoice.KsefNumber?.Value,
            invoice.XmlSha256Hash,
            invoice.CategoryId,
            categoryName,
            invoice.CategorizationSource,
            invoice.PaymentStatus,
            invoice.TotalGross,
            invoice.RawXmlBlobPath);
    }

    private static string ResolveExtension(string? fileName, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var ext = Path.GetExtension(fileName.Trim()).ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(ext))
            {
                return ext;
            }
        }

        return contentType?.Trim().ToLowerInvariant() switch
        {
            "application/pdf" => ".pdf",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            _ => string.Empty
        };
    }

    private static string ResolveContentType(string extension) => extension switch
    {
        ".pdf" => "application/pdf",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        _ => "application/octet-stream"
    };
}
