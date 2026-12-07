using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Exports;

/// <summary>
/// Generates a Polish A4 PDF summary document for a single invoice or manual expense.
/// </summary>
public sealed class GenerateInvoicePdfQueryHandler
    : IQueryHandler<GenerateInvoicePdfQuery, FileExportDto>
{
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IInvoicePdfGenerator _pdfGenerator;

    public GenerateInvoicePdfQueryHandler(
        IInvoiceRepository invoiceRepository,
        IInvoicePdfGenerator pdfGenerator)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _pdfGenerator = pdfGenerator ?? throw new ArgumentNullException(nameof(pdfGenerator));
    }

    public async Task<Result<FileExportDto>> HandleAsync(
        GenerateInvoicePdfQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var invoice = await _invoiceRepository.GetByIdWithLinesAsync(query.InvoiceId, cancellationToken);
        if (invoice is null)
        {
            return DomainErrors.Invoice.NotFound(query.InvoiceId);
        }

        var categoryName = invoice.Category?.Name
            ?? await _invoiceRepository.GetCategoryNameAsync(invoice.CategoryId, cancellationToken);

        var lines = invoice.Lines
            .OrderBy(line => line.LineNumber)
            .Select(line => new InvoiceLineDto(
                line.Id,
                line.LineNumber,
                line.ProductName,
                line.NormalizedProductName,
                line.UnitOfMeasure,
                line.Quantity,
                line.UnitNetPrice,
                line.NetAmount,
                line.VatRateCode,
                line.VatAmount,
                line.GrossAmount))
            .ToList();

        var detail = new InvoiceDetailDto(
            invoice.Id,
            invoice.KsefNumber?.Value,
            invoice.XmlSha256Hash,
            invoice.InvoiceNumber.Value,
            invoice.SupplierNip?.Value,
            invoice.SupplierName,
            invoice.BuyerNip?.Value,
            invoice.IssueDate,
            invoice.SaleDate,
            invoice.DueDate,
            invoice.IsDueDateEstimated,
            invoice.Currency,
            invoice.TotalNet,
            invoice.TotalVat,
            invoice.TotalGross,
            invoice.PaidAmount,
            invoice.RemainingAmount,
            invoice.PaidAtUtc,
            invoice.PaymentStatus,
            invoice.CategoryId,
            categoryName,
            invoice.CategorizationSource,
            invoice.IngestionSource,
            invoice.RawXmlBlobPath,
            invoice.ImportedAtUtc,
            lines,
            invoice.PaymentMethod,
            invoice.AttachmentBlobPath,
            invoice.AttachmentFileName);

        var bytes = _pdfGenerator.Generate(detail);
        var sanitizedNumber = SanitizeFileNameSegment(invoice.InvoiceNumber.Value);

        return Result.Success(new FileExportDto(
            $"faktura-{sanitizedNumber}.pdf",
            "application/pdf",
            bytes));
    }

    private static string SanitizeFileNameSegment(string raw)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var chars = raw.Trim()
            .Select(c => c is '/' or '\\' || char.IsWhiteSpace(c) || invalidChars.Contains(c) ? '-' : c)
            .ToArray();

        var sanitized = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(sanitized) ? "dokument" : sanitized;
    }
}
