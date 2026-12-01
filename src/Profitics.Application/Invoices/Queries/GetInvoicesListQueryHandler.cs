using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Queries;

/// <summary>
/// Handles paginated and filtered invoice summary queries.
/// </summary>
public sealed class GetInvoicesListQueryHandler
    : IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>>
{
    private const int DefaultPageSize = 25;
    private const int MaxPageSize = 500;

    private readonly IInvoiceRepository _invoiceRepository;

    public GetInvoicesListQueryHandler(IInvoiceRepository invoiceRepository)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
    }

    public async Task<Result<PagedResult<InvoiceSummaryDto>>> HandleAsync(
        GetInvoicesListQuery query,
        CancellationToken cancellationToken = default)
    {
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? DefaultPageSize : Math.Min(query.PageSize, MaxPageSize);
        var normalizedSearch = string.IsNullOrWhiteSpace(query.SearchTerm) ? null : query.SearchTerm.Trim();

        var result = await _invoiceRepository.GetPagedAsync(
            query.Status,
            query.CategoryId,
            normalizedSearch,
            query.DateFrom,
            query.DateTo,
            page,
            pageSize,
            cancellationToken);

        return Result.Success(result);
    }
}
