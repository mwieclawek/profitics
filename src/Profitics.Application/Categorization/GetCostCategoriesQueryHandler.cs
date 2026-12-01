using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Categorization;

/// <summary>
/// Handles retrieval of all cost categories ordered for UI display.
/// </summary>
public sealed class GetCostCategoriesQueryHandler
    : IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>>
{
    private readonly IInvoiceRepository _invoiceRepository;

    public GetCostCategoriesQueryHandler(IInvoiceRepository invoiceRepository)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
    }

    public async Task<Result<IReadOnlyList<CostCategoryDto>>> HandleAsync(
        GetCostCategoriesQuery query,
        CancellationToken cancellationToken = default)
    {
        var categories = await _invoiceRepository.GetAllCategoriesAsync(cancellationToken);
        return Result.Success(categories);
    }
}
