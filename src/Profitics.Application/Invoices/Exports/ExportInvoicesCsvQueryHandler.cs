using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Exports;

/// <summary>
/// Exports filtered purchase invoices and manual costs as a Polish UTF-8 BOM CSV file.
/// </summary>
public sealed class ExportInvoicesCsvQueryHandler
    : IQueryHandler<ExportInvoicesCsvQuery, FileExportDto>
{
    private const int ExportPageSize = 10000;

    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IInvoiceCsvExporter _csvExporter;
    private readonly TimeProvider _timeProvider;

    public ExportInvoicesCsvQueryHandler(
        IInvoiceRepository invoiceRepository,
        IInvoiceCsvExporter csvExporter,
        TimeProvider? timeProvider = null)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _csvExporter = csvExporter ?? throw new ArgumentNullException(nameof(csvExporter));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<Result<FileExportDto>> HandleAsync(
        ExportInvoicesCsvQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var normalizedSearch = string.IsNullOrWhiteSpace(query.SearchTerm) ? null : query.SearchTerm.Trim();

        var paged = await _invoiceRepository.GetPagedAsync(
            query.Status,
            query.CategoryId,
            normalizedSearch,
            query.DateFrom,
            query.DateTo,
            page: 1,
            pageSize: ExportPageSize,
            cancellationToken);

        var bytes = _csvExporter.Export(paged.Items);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var fileName = $"profitics-faktury-{utcNow:yyyyMMdd-HHmm}.csv";

        return Result.Success(new FileExportDto(fileName, "text/csv; charset=utf-8", bytes));
    }
}
