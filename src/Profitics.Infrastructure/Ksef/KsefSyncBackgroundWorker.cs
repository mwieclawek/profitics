using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Hosted background worker consuming queued KSeF sync items and recovering interrupted backfill runs on startup.
/// </summary>
public sealed class KsefSyncBackgroundWorker : BackgroundService
{
    private readonly KsefSyncCoordinator _coordinator;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<KsefSyncBackgroundWorker> _logger;

    public KsefSyncBackgroundWorker(
        KsefSyncCoordinator coordinator,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<KsefSyncBackgroundWorker> logger)
    {
        _coordinator = coordinator;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverUnfinishedRunsAsync(stoppingToken);

        await foreach (var workItem in _coordinator.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await _coordinator.ExecuteQueuedItemAsync(workItem.SyncLogId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unexpected error escaping KSeF queued execution for run {SyncLogId}; keeping worker loop alive.",
                    workItem.SyncLogId);
                await _coordinator.MarkRunFailedSafelyAsync(workItem.SyncLogId, ex.Message);
            }
        }
    }

    public async Task RecoverUnfinishedRunsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var syncLogRepo = scope.ServiceProvider.GetService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetService<IUnitOfWork>();
            var configRepo = scope.ServiceProvider.GetService<IKsefConfigurationRepository>();
            var scheduleUpdater = scope.ServiceProvider.GetService<IKsefScheduleUpdater>();

            if (configRepo is not null && scheduleUpdater is not null)
            {
                var config = await configRepo.GetAsync(cancellationToken);
                if (config is not null)
                {
                    scheduleUpdater.SyncSchedule(config.AutoSyncEnabled, config.SyncIntervalMinutes);
                }
            }

            if (syncLogRepo is null || unitOfWork is null)
            {
                return;
            }

            var unfinished = await syncLogRepo.GetUnfinishedRunsAsync(cancellationToken);
            if (unfinished.Count == 0)
            {
                return;
            }

            var queuedCount = unfinished.Count(x => x.Status == SyncStatus.Queued);
            var runningCount = unfinished.Count(x => x.Status == SyncStatus.Running);
            _logger.LogInformation(
                "Recovering {Total} unfinished KSeF sync run(s) on startup (Queued={Queued}, Running={Running}).",
                unfinished.Count,
                queuedCount,
                runningCount);

            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            var toRequeue = new List<Guid>();

            foreach (var run in unfinished)
            {
                if (run.Mode == KsefSyncMode.Incremental)
                {
                    run.MarkFailed(utcNow, "Synchronizacja przyrostowa została przerwana przez restart aplikacji.");
                    continue;
                }

                if (run.ResumeAttemptCount >= KsefSyncLog.MaxAutoResumeAttempts)
                {
                    run.MarkFailed(
                        utcNow,
                        $"Przekroczono maksymalną liczbę automatycznych wznowień ({KsefSyncLog.MaxAutoResumeAttempts}) po restarcie aplikacji.");
                    continue;
                }

                run.IncrementResumeAttempt(utcNow);
                toRequeue.Add(run.Id);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);

            foreach (var runId in toRequeue)
            {
                _logger.LogInformation("Re-queueing interrupted KSeF backfill run {SyncLogId} after startup.", runId);
                await _coordinator.RequeueRecoveredRunAsync(runId, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Skipped KSeF startup recovery due to database/host initialization state.");
        }
    }
}
