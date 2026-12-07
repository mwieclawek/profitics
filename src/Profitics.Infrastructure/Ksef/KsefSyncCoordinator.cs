using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Ksef;

internal sealed record KsefSyncWorkItem(Guid SyncLogId);

/// <summary>
/// Coordinates single-flight KSeF backfill and incremental polling across the background channel
/// and Hangfire scheduled ticks, exposing live execution status snapshots.
/// </summary>
public sealed class KsefSyncCoordinator : IKsefSyncCoordinator, IDisposable
{
    public const int MaxBackfillDays = 730;
    public const int DefaultInitialLookbackDays = 30;
    public const int DefaultIncrementalOverlapMinutes = 15;

    private readonly Channel<KsefSyncWorkItem> _channel;
    private readonly SemaphoreSlim _singleFlightLock = new(1, 1);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly KsefOptions _options;
    private readonly ILogger<KsefSyncCoordinator> _logger;
    private readonly object _snapshotGate = new();

    private KsefSyncStatusDto? _liveSnapshot;

    public KsefSyncCoordinator(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<KsefOptions> options,
        ILogger<KsefSyncCoordinator> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _channel = Channel.CreateBounded<KsefSyncWorkItem>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    internal ChannelReader<KsefSyncWorkItem> Reader => _channel.Reader;

    public async Task<Result<KsefSyncStatusDto>> EnqueueBackfillAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var normalizedFrom = DateTime.SpecifyKind(fromUtc.ToUniversalTime(), DateTimeKind.Utc);
        var normalizedTo = DateTime.SpecifyKind(toUtc.ToUniversalTime(), DateTimeKind.Utc);

        if (normalizedFrom >= normalizedTo)
        {
            return DomainErrors.KsefApi.InvalidDateRange("Data początkowa musi być wcześniejsza niż data końcowa.");
        }

        if (normalizedFrom > utcNow)
        {
            return DomainErrors.KsefApi.InvalidDateRange("Data początkowa backfillu nie może być w przyszłości.");
        }

        if ((normalizedTo - normalizedFrom) > TimeSpan.FromDays(MaxBackfillDays))
        {
            return DomainErrors.KsefApi.InvalidDateRange($"Maksymalny zakres jednorazowego backfillu wynosi {MaxBackfillDays} dni (24 miesiące).");
        }

        return await EnqueueRunInternalAsync(
            KsefSyncMode.Backfill,
            normalizedFrom,
            normalizedTo > utcNow ? utcNow : normalizedTo,
            cancellationToken);
    }

    public async Task<Result<KsefSyncStatusDto>> EnqueueIncrementalAsync(
        CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
        var config = await configRepo.GetAsync(cancellationToken);

        if (config is null || (config.ConnectionStatus == KsefConnectionStatus.NotConfigured && !config.HasStoredCredentials()))
        {
            return DomainErrors.KsefApi.NotConfigured;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var (fromUtc, toUtc) = ResolveIncrementalWindow(config, utcNow);

        return await EnqueueRunInternalAsync(KsefSyncMode.Incremental, fromUtc, toUtc, cancellationToken);
    }

    public async Task TryRunScheduledIncrementalAsync(CancellationToken cancellationToken = default)
    {
        if (!await _singleFlightLock.WaitAsync(0, cancellationToken))
        {
            _logger.LogInformation("Skipping scheduled KSeF incremental sync because another sync run is already active.");
            return;
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
            var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var engine = scope.ServiceProvider.GetRequiredService<KsefSyncEngine>();

            var config = await configRepo.GetAsync(cancellationToken);
            if (config is null
                || !config.AutoSyncEnabled
                || (config.ConnectionStatus == KsefConnectionStatus.NotConfigured && !config.HasStoredCredentials()))
            {
                return;
            }

            var active = await syncLogRepo.GetActiveAsync(cancellationToken);
            if (active is not null)
            {
                _logger.LogInformation("Skipping scheduled KSeF sync because run {RunId} is active in DB.", active.Id);
                return;
            }

            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            var (fromUtc, toUtc) = ResolveIncrementalWindow(config, utcNow);
            var chunks = KsefDateWindowChunker.Split(fromUtc, toUtc);
            var log = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, fromUtc, toUtc, chunks.Count, utcNow);

            await syncLogRepo.AddAsync(log, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            UpdateLiveSnapshot(log, config.LastSyncedKsefTimestampUtc, isRunning: true);

            try
            {
                await engine.ExecuteRunAsync(
                    log.Id,
                    updatedLog => UpdateLiveSnapshot(updatedLog, config.LastSyncedKsefTimestampUtc, isRunning: updatedLog.Status is SyncStatus.Queued or SyncStatus.Running),
                    cancellationToken);
            }
            finally
            {
                ClearLiveSnapshot();
            }
        }
        finally
        {
            _singleFlightLock.Release();
        }
    }

    public async Task<KsefSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        lock (_snapshotGate)
        {
            if (_liveSnapshot is { IsRunning: true })
            {
                return _liveSnapshot;
            }
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
        var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();

        var config = await configRepo.GetAsync(cancellationToken);
        var active = await syncLogRepo.GetActiveAsync(cancellationToken);
        var latestCompleted = await syncLogRepo.GetLatestCompletedAsync(cancellationToken);

        if (active is not null)
        {
            return new KsefSyncStatusDto(
                IsRunning: true,
                ActiveRunId: active.Id,
                Mode: active.Mode,
                Status: active.Status,
                StartedAtUtc: active.StartedAtUtc,
                RequestedFromUtc: active.RequestedFromUtc,
                RequestedToUtc: active.RequestedToUtc,
                CurrentChunkFromUtc: active.CurrentChunkFromUtc,
                CurrentChunkToUtc: active.CurrentChunkToUtc,
                TotalChunks: active.TotalChunks,
                CompletedChunks: active.CompletedChunks,
                FetchedCount: active.FetchedCount,
                ImportedCount: active.ImportedCount,
                SkippedDuplicateCount: active.SkippedDuplicateCount,
                FailedCount: active.FailedCount,
                LastSyncedKsefTimestampUtc: config?.LastSyncedKsefTimestampUtc,
                ErrorMessage: active.ErrorMessage,
                LastCompletedRun: latestCompleted);
        }

        return new KsefSyncStatusDto(
            IsRunning: false,
            ActiveRunId: null,
            Mode: latestCompleted?.Mode,
            Status: latestCompleted?.Status,
            StartedAtUtc: latestCompleted?.StartedAtUtc,
            RequestedFromUtc: latestCompleted?.RequestedFromUtc,
            RequestedToUtc: latestCompleted?.RequestedToUtc,
            CurrentChunkFromUtc: null,
            CurrentChunkToUtc: null,
            TotalChunks: latestCompleted?.TotalChunks ?? 0,
            CompletedChunks: latestCompleted?.CompletedChunks ?? 0,
            FetchedCount: latestCompleted?.FetchedCount ?? 0,
            ImportedCount: latestCompleted?.ImportedCount ?? 0,
            SkippedDuplicateCount: latestCompleted?.SkippedDuplicateCount ?? 0,
            FailedCount: latestCompleted?.FailedCount ?? 0,
            LastSyncedKsefTimestampUtc: config?.LastSyncedKsefTimestampUtc,
            ErrorMessage: latestCompleted?.ErrorMessage,
            LastCompletedRun: latestCompleted);
    }

    internal async Task ExecuteQueuedItemAsync(Guid syncLogId, CancellationToken cancellationToken)
    {
        await _singleFlightLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var engine = scope.ServiceProvider.GetRequiredService<KsefSyncEngine>();
            var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
            var config = await configRepo.GetAsync(cancellationToken);

            await engine.ExecuteRunAsync(
                syncLogId,
                updatedLog => UpdateLiveSnapshot(updatedLog, config?.LastSyncedKsefTimestampUtc, isRunning: updatedLog.Status is SyncStatus.Queued or SyncStatus.Running),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("KSeF sync worker cancelled while executing run {SyncLogId}.", syncLogId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception while executing queued KSeF sync run {SyncLogId}.", syncLogId);
            await MarkRunFailedSafelyAsync(syncLogId, ex.Message);
        }
        finally
        {
            ClearLiveSnapshot();
            _singleFlightLock.Release();
        }
    }

    internal ValueTask RequeueRecoveredRunAsync(Guid syncLogId, CancellationToken cancellationToken) =>
        _channel.Writer.WriteAsync(new KsefSyncWorkItem(syncLogId), cancellationToken);

    private async Task<Result<KsefSyncStatusDto>> EnqueueRunInternalAsync(
        KsefSyncMode mode,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken)
    {
        lock (_snapshotGate)
        {
            if (_liveSnapshot is { IsRunning: true })
            {
                return DomainErrors.KsefApi.SyncAlreadyRunning;
            }
        }

        if (_singleFlightLock.CurrentCount == 0)
        {
            return DomainErrors.KsefApi.SyncAlreadyRunning;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
        var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var config = await configRepo.GetAsync(cancellationToken);
        if (config is null || (config.ConnectionStatus == KsefConnectionStatus.NotConfigured && !config.HasStoredCredentials()))
        {
            return DomainErrors.KsefApi.NotConfigured;
        }

        var existingActive = await syncLogRepo.GetActiveAsync(cancellationToken);
        if (existingActive is not null)
        {
            return DomainErrors.KsefApi.SyncAlreadyRunning;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var chunks = KsefDateWindowChunker.Split(fromUtc, toUtc);
        var log = KsefSyncLog.CreateQueued(mode, fromUtc, toUtc, chunks.Count, utcNow);

        await syncLogRepo.AddAsync(log, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        UpdateLiveSnapshot(log, config.LastSyncedKsefTimestampUtc, isRunning: true);

        if (!_channel.Writer.TryWrite(new KsefSyncWorkItem(log.Id)))
        {
            log.MarkFailed(_timeProvider.GetUtcNow().UtcDateTime, "Kolejka synchronizacji KSeF jest pełna.");
            await unitOfWork.SaveChangesAsync(cancellationToken);
            ClearLiveSnapshot();
            return DomainErrors.KsefApi.SyncAlreadyRunning;
        }

        return await GetStatusAsync(cancellationToken);
    }

    private (DateTime FromUtc, DateTime ToUtc) ResolveIncrementalWindow(KsefConfiguration config, DateTime utcNow)
    {
        var overlapMinutes = _options.OverlapMinutes > 0
            ? _options.OverlapMinutes
            : DefaultIncrementalOverlapMinutes;

        var fromUtc = config.LastSyncedKsefTimestampUtc.HasValue
            ? config.LastSyncedKsefTimestampUtc.Value.AddMinutes(-overlapMinutes)
            : utcNow.AddDays(-DefaultInitialLookbackDays).AddMinutes(-overlapMinutes);

        return (fromUtc, utcNow);
    }

    private async Task MarkRunFailedSafelyAsync(Guid syncLogId, string errorMessage)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var log = await syncLogRepo.GetByIdAsync(syncLogId, CancellationToken.None);
            if (log is not null && log.Status is SyncStatus.Queued or SyncStatus.Running)
            {
                log.MarkFailed(_timeProvider.GetUtcNow().UtcDateTime, errorMessage);
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to mark KSeF sync run {SyncLogId} as Failed after unhandled error.", syncLogId);
        }
    }

    private void UpdateLiveSnapshot(KsefSyncLog log, DateTime? cursorUtc, bool isRunning)
    {
        lock (_snapshotGate)
        {
            _liveSnapshot = new KsefSyncStatusDto(
                IsRunning: isRunning,
                ActiveRunId: isRunning ? log.Id : null,
                Mode: log.Mode,
                Status: log.Status,
                StartedAtUtc: log.StartedAtUtc,
                RequestedFromUtc: log.RequestedFromUtc,
                RequestedToUtc: log.RequestedToUtc,
                CurrentChunkFromUtc: log.CurrentChunkFromUtc,
                CurrentChunkToUtc: log.CurrentChunkToUtc,
                TotalChunks: log.TotalChunks,
                CompletedChunks: log.CompletedChunks,
                FetchedCount: log.FetchedCount,
                ImportedCount: log.ImportedCount,
                SkippedDuplicateCount: log.SkippedDuplicateCount,
                FailedCount: log.FailedCount,
                LastSyncedKsefTimestampUtc: cursorUtc,
                ErrorMessage: log.ErrorMessage,
                LastCompletedRun: null);
        }
    }

    private void ClearLiveSnapshot()
    {
        lock (_snapshotGate)
        {
            _liveSnapshot = null;
        }
    }

    public void Dispose() => _singleFlightLock.Dispose();
}
