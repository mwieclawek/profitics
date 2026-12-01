using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Sales;

/// <summary>
/// Returns recent GoPOS CSV import audit batches ordered newest first.
/// </summary>
public sealed class GetSalesImportBatchesQueryHandler : IQueryHandler<GetSalesImportBatchesQuery, IReadOnlyList<SalesImportBatchDto>>
{
    private readonly ISalesRepository _salesRepository;

    public GetSalesImportBatchesQueryHandler(ISalesRepository salesRepository)
    {
        _salesRepository = salesRepository;
    }

    public async Task<Result<IReadOnlyList<SalesImportBatchDto>>> HandleAsync(
        GetSalesImportBatchesQuery query,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(query.Take, 1, 200);
        var batches = await _salesRepository.GetRecentBatchesAsync(take, cancellationToken);
        return Result.Success(batches);
    }
}
