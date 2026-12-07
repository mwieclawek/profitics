using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Returns the live status of any active or most recently completed KSeF synchronization run.
/// </summary>
public sealed class GetKsefSyncStatusQueryHandler
    : IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto>
{
    private readonly IKsefSyncCoordinator _syncCoordinator;

    public GetKsefSyncStatusQueryHandler(IKsefSyncCoordinator syncCoordinator)
    {
        _syncCoordinator = syncCoordinator ?? throw new ArgumentNullException(nameof(syncCoordinator));
    }

    public async Task<Result<KsefSyncStatusDto>> HandleAsync(
        GetKsefSyncStatusQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var status = await _syncCoordinator.GetStatusAsync(cancellationToken);
        return Result.Success(status);
    }
}
