using System.Security.Cryptography;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Imports a single KSeF XML invoice idempotently, archives the raw payload in Blob Storage,
/// categorizes it automatically, and persists the invoice aggregate.
/// </summary>
public sealed class UploadInvoiceXmlCommandHandler
    : ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>
{
    public const int MaxXmlFileSizeBytes = 5 * 1024 * 1024;

    private readonly IKsefXmlParser _xmlParser;
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IBlobStorageService _blobStorageService;
    private readonly ICategorizationEngine _categorizationEngine;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UploadInvoiceXmlCommandHandler> _logger;

    public UploadInvoiceXmlCommandHandler(
        IKsefXmlParser xmlParser,
        IInvoiceRepository invoiceRepository,
        IBlobStorageService blobStorageService,
        ICategorizationEngine categorizationEngine,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<UploadInvoiceXmlCommandHandler> logger)
    {
        _xmlParser = xmlParser;
        _invoiceRepository = invoiceRepository;
        _blobStorageService = blobStorageService;
        _categorizationEngine = categorizationEngine;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<Result<ImportInvoiceResultDto>> HandleAsync(
        UploadInvoiceXmlCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.XmlBytes is null || command.XmlBytes.Length == 0)
        {
            return DomainErrors.Invoice.EmptyFile;
        }

        if (command.XmlBytes.Length > MaxXmlFileSizeBytes)
        {
            return DomainErrors.Invoice.FileTooLarge(MaxXmlFileSizeBytes);
        }

        var xmlSha256Hash = Convert.ToHexString(SHA256.HashData(command.XmlBytes)).ToLowerInvariant();

        if (await _invoiceRepository.ExistsByXmlHashAsync(xmlSha256Hash, cancellationToken))
        {
            _logger.LogInformation(
                "Skipping duplicate XML file '{FileName}' with SHA-256 '{Hash}'.",
                command.FileName,
                xmlSha256Hash);
            return DomainErrors.Invoice.DuplicateXmlHash(xmlSha256Hash);
        }

        var parseResult = _xmlParser.Parse(command.XmlBytes, command.ExplicitKsefNumber);
        if (parseResult.IsFailure)
        {
            return parseResult.Error;
        }

        var parsed = parseResult.Value;

        if (!string.IsNullOrWhiteSpace(parsed.KsefNumber)
            && await _invoiceRepository.ExistsByKsefNumberAsync(parsed.KsefNumber, cancellationToken))
        {
            _logger.LogInformation(
                "Skipping duplicate invoice with KSeF number '{KsefNumber}'.",
                parsed.KsefNumber);
            return DomainErrors.Invoice.DuplicateKsefNumber(parsed.KsefNumber);
        }

        var deterministicBlobPath = $"{parsed.IssueDate:yyyy}/{parsed.IssueDate:MM}/{parsed.XmlSha256Hash}.xml";
        var uploadResult = await _blobStorageService.UploadAsync(
            BlobContainers.RawInvoices,
            deterministicBlobPath,
            command.XmlBytes,
            "application/xml",
            cancellationToken);

        if (uploadResult.IsFailure)
        {
            return uploadResult.Error;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var todayLocalDate = PolishTimeHelper.GetToday(_timeProvider);

        var invoiceResult = Invoice.Create(
            parsed.KsefNumber,
            parsed.XmlSha256Hash,
            parsed.InvoiceNumber,
            parsed.SupplierNip,
            parsed.SupplierName,
            parsed.BuyerNip,
            parsed.IssueDate,
            parsed.SaleDate,
            parsed.DueDate,
            parsed.IsDueDateEstimated,
            parsed.Currency,
            parsed.TotalNet,
            parsed.TotalVat,
            parsed.TotalGross,
            parsed.IsInitiallyPaid,
            command.IngestionSource,
            uploadResult.Value,
            utcNow,
            todayLocalDate);

        if (invoiceResult.IsFailure)
        {
            return invoiceResult.Error;
        }

        var invoice = invoiceResult.Value;

        foreach (var line in parsed.Lines)
        {
            var lineResult = invoice.AddLine(
                line.LineNumber,
                line.ProductName,
                line.UnitOfMeasure,
                line.Quantity,
                line.UnitNetPrice,
                line.NetAmount,
                line.VatRateCode,
                line.VatAmount,
                line.GrossAmount);

            if (lineResult.IsFailure)
            {
                return lineResult.Error;
            }
        }

        var decision = await _categorizationEngine.CategorizeAsync(invoice, cancellationToken);
        invoice.AssignCategory(decision.CategoryId, decision.Source, utcNow);

        await _invoiceRepository.AddAsync(invoice, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var categoryName = await _invoiceRepository.GetCategoryNameAsync(invoice.CategoryId, cancellationToken);

        _logger.LogInformation(
            "Imported invoice {InvoiceNumber} ({InvoiceId}) with category {CategoryName} via {Source}.",
            invoice.InvoiceNumber.Value,
            invoice.Id,
            categoryName,
            invoice.CategorizationSource);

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
}
