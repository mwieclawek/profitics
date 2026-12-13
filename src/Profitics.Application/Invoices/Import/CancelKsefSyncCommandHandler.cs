using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Cancels the active or queued KSeF synchronization run via the coordinator.
/// </summary>
public sealed class CancelKsefSyncCommandHandler
    : ICommandHandler<CancelKsefSyncCommand, KsefSyncStatusDto>
{
    private readonly IKsefSyncCoordinator _syncCoordinator;

    public CancelKsefSyncCommandHandler(IKsefSyncCoordinator syncCoordinator)
    {
        _syncCoordinator = syncCoordinator ?? throw new ArgumentNullException(nameof(syncCoordinator));
    }

    public Task<Result<KsefSyncStatusDto>> HandleAsync(
        CancelKsefSyncCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _syncCoordinator.CancelActiveRunAsync(cancellationToken);
    }
}
