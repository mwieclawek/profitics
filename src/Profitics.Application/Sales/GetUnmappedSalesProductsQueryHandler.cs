using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Sales;

/// <summary>
/// Returns distinct GoPOS products currently classified as <see cref="Profitics.Domain.Enums.SalesCategory.Unmapped"/>.
/// </summary>
public sealed class GetUnmappedSalesProductsQueryHandler : IQueryHandler<GetUnmappedSalesProductsQuery, IReadOnlyList<UnmappedProductDto>>
{
    private readonly ISalesRepository _salesRepository;

    public GetUnmappedSalesProductsQueryHandler(ISalesRepository salesRepository)
    {
        _salesRepository = salesRepository;
    }

    public async Task<Result<IReadOnlyList<UnmappedProductDto>>> HandleAsync(
        GetUnmappedSalesProductsQuery query,
        CancellationToken cancellationToken = default)
    {
        var unmapped = await _salesRepository.GetUnmappedProductsAsync(cancellationToken);
        return Result.Success(unmapped);
    }
}
