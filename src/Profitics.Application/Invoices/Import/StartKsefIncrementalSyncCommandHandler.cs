using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Enqueues an asynchronous incremental KSeF check-now run using the persistent cursor.
/// </summary>
public sealed class StartKsefIncrementalSyncCommandHandler
    : ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto>
{
    private readonly IKsefSyncCoordinator _syncCoordinator;

    public StartKsefIncrementalSyncCommandHandler(IKsefSyncCoordinator syncCoordinator)
    {
        _syncCoordinator = syncCoordinator ?? throw new ArgumentNullException(nameof(syncCoordinator));
    }

    public Task<Result<KsefSyncStatusDto>> HandleAsync(
        StartKsefIncrementalSyncCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _syncCoordinator.EnqueueIncrementalAsync(cancellationToken);
    }
}
