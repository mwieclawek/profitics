using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Queries;

/// <summary>
/// Handles retrieval of full invoice details including all <c>FaWiersz</c> line items.
/// </summary>
public sealed class GetInvoiceDetailQueryHandler
    : IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto>
{
    private readonly IInvoiceRepository _invoiceRepository;

    public GetInvoiceDetailQueryHandler(IInvoiceRepository invoiceRepository)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
    }

    public async Task<Result<InvoiceDetailDto>> HandleAsync(
        GetInvoiceDetailQuery query,
        CancellationToken cancellationToken = default)
    {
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

        return Result.Success(detail);
    }
}
