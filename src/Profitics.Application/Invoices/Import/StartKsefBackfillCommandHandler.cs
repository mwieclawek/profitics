using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Enqueues an asynchronous chunked historical KSeF backfill run.
/// </summary>
public sealed class StartKsefBackfillCommandHandler
    : ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto>
{
    private readonly IKsefSyncCoordinator _syncCoordinator;

    public StartKsefBackfillCommandHandler(IKsefSyncCoordinator syncCoordinator)
    {
        _syncCoordinator = syncCoordinator ?? throw new ArgumentNullException(nameof(syncCoordinator));
    }

    public Task<Result<KsefSyncStatusDto>> HandleAsync(
        StartKsefBackfillCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _syncCoordinator.EnqueueBackfillAsync(command.FromUtc, command.ToUtc, cancellationToken);
    }
}
