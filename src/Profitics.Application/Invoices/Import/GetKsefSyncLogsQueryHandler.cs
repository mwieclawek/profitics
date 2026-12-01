using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Returns recent KSeF synchronization execution logs for operational monitoring.
/// </summary>
public sealed class GetKsefSyncLogsQueryHandler
    : IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>>
{
    private readonly IKsefSyncLogRepository _syncLogRepository;

    public GetKsefSyncLogsQueryHandler(IKsefSyncLogRepository syncLogRepository)
    {
        _syncLogRepository = syncLogRepository;
    }

    public async Task<Result<IReadOnlyList<KsefSyncLogDto>>> HandleAsync(
        GetKsefSyncLogsQuery query,
        CancellationToken cancellationToken = default)
    {
        var take = query.Take <= 0 ? 20 : Math.Min(query.Take, 200);
        var logs = await _syncLogRepository.GetRecentLogsAsync(take, cancellationToken);
        return Result.Success(logs);
    }
}
