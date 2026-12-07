using Hangfire;
using Microsoft.Extensions.Logging;
using Profitics.Application.Common.Interfaces;

namespace Profitics.Infrastructure.BackgroundJobs;

/// <summary>
/// Hangfire recurring background job executing conditional incremental KSeF 2.0 invoice polling.
/// </summary>
public sealed class KsefSyncJob
{
    private readonly IKsefSyncCoordinator _syncCoordinator;
    private readonly ILogger<KsefSyncJob> _logger;

    public KsefSyncJob(
        IKsefSyncCoordinator syncCoordinator,
        ILogger<KsefSyncJob> logger)
    {
        _syncCoordinator = syncCoordinator;
        _logger = logger;
    }

    [DisableConcurrentExecution(300)]
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Evaluating scheduled Hangfire KSeF incremental sync job.");
        await _syncCoordinator.TryRunScheduledIncrementalAsync(cancellationToken);
    }
}
