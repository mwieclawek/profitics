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
    private readonly SemaphoreSlim _heartbeatLock = new(1, 1);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly KsefOptions _options;
    private readonly ILogger<KsefSyncCoordinator> _logger;
    private readonly object _snapshotGate = new();

    private KsefSyncStatusDto? _liveSnapshot;
    private DateTime _liveSnapshotUpdatedAtUtc;
    private Guid? _activeExecutingRunId;
    private CancellationTokenSource? _activeRunCts;
    private readonly HashSet<Guid> _userCancelledRunIds = [];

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
        var normalizedFrom = PolishTimeHelper.EnsureUtc(fromUtc);
        var normalizedTo = PolishTimeHelper.EnsureUtc(toUtc);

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

    public async Task<Result<KsefSyncStatusDto>> CancelActiveRunAsync(
        CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? ctsToCancel;
        Guid? activeRunId;

        lock (_snapshotGate)
        {
            ctsToCancel = _activeRunCts;
            activeRunId = _activeExecutingRunId;
            if (activeRunId.HasValue)
            {
                _userCancelledRunIds.Add(activeRunId.Value);
            }

            _liveSnapshot = null;
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var unfinished = await syncLogRepo.GetUnfinishedRunsAsync(cancellationToken);
            if (unfinished.Count > 0)
            {
                var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                lock (_snapshotGate)
                {
                    foreach (var run in unfinished)
                    {
                        _userCancelledRunIds.Add(run.Id);
                    }
                }

                foreach (var run in unfinished)
                {
                    run.MarkCancelled(utcNow, "Synchronizacja została anulowana przez użytkownika.");
                }

                await unitOfWork.SaveChangesAsync(cancellationToken);

                _logger.LogInformation(
                    "Cancelled {Count} active/queued KSeF sync run(s) upon user request.",
                    unfinished.Count);
            }
        }

        return Result.Success(await GetStatusAsync(cancellationToken));
    }

    public async Task<Result<KsefSyncResultDto?>> RunIncrementalSyncNowAsync(
        CancellationToken cancellationToken = default)
    {
        if (!await _singleFlightLock.WaitAsync(0, cancellationToken))
        {
            return DomainErrors.KsefApi.SyncAlreadyRunning;
        }

        try
        {
            return await ExecuteIncrementalSyncCoreAsync(
                requireAutoSyncEnabled: false,
                cancellationToken);
        }
        finally
        {
            _singleFlightLock.Release();
        }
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
            await ExecuteIncrementalSyncCoreAsync(
                requireAutoSyncEnabled: true,
                cancellationToken);
        }
        finally
        {
            _singleFlightLock.Release();
        }
    }

    private async Task<Result<KsefSyncResultDto?>> ExecuteIncrementalSyncCoreAsync(
        bool requireAutoSyncEnabled,
        CancellationToken cancellationToken)
    {
        await CleanupStaleRunsAsync(cancellationToken);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
        var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var engine = scope.ServiceProvider.GetRequiredService<KsefSyncEngine>();

        var active = await syncLogRepo.GetActiveAsync(cancellationToken);
        if (active is not null)
        {
            _logger.LogInformation("Skipping KSeF incremental sync because run {RunId} is active in DB.", active.Id);
            return DomainErrors.KsefApi.SyncAlreadyRunning;
        }

        var config = await configRepo.GetAsync(cancellationToken);
        if (config is null
            || (config.ConnectionStatus == KsefConnectionStatus.NotConfigured && !config.HasStoredCredentials()))
        {
            return Result.Success<KsefSyncResultDto?>(null);
        }

        if (requireAutoSyncEnabled && !config.AutoSyncEnabled)
        {
            return Result.Success<KsefSyncResultDto?>(null);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var (fromUtc, toUtc) = ResolveIncrementalWindow(config, utcNow);
        var chunks = KsefDateWindowChunker.Split(fromUtc, toUtc);
        var log = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, fromUtc, toUtc, chunks.Count, utcNow);

        await syncLogRepo.AddAsync(log, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        UpdateLiveSnapshot(log, config.LastSyncedKsefTimestampUtc, isRunning: true);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        RegisterActiveExecution(log.Id, linkedCts);

        try
        {
            var runResult = await engine.ExecuteRunAsync(
                log.Id,
                updatedLog => UpdateLiveSnapshot(updatedLog, config.LastSyncedKsefTimestampUtc, isRunning: updatedLog.Status is SyncStatus.Queued or SyncStatus.Running),
                linkedCts.Token,
                ct => TouchRunHeartbeatAsync(log.Id, ct));

            if (runResult.IsSuccess)
            {
                var dto = runResult.Value;
                return Result.Success<KsefSyncResultDto?>(new KsefSyncResultDto(
                    dto.Id,
                    dto.Status,
                    dto.FetchedCount,
                    dto.ImportedCount,
                    dto.SkippedDuplicateCount,
                    dto.FailedCount,
                    dto.ErrorMessage));
            }

            var failedLog = await syncLogRepo.GetByIdAsync(log.Id, CancellationToken.None);
            return Result.Success<KsefSyncResultDto?>(new KsefSyncResultDto(
                log.Id,
                failedLog?.Status ?? SyncStatus.Failed,
                failedLog?.FetchedCount ?? 0,
                failedLog?.ImportedCount ?? 0,
                failedLog?.SkippedDuplicateCount ?? 0,
                failedLog?.FailedCount ?? 0,
                failedLog?.ErrorMessage ?? runResult.Error.Message));
        }
        catch (OperationCanceledException)
        {
            if (ConsumeUserCancellation(log.Id))
            {
                _logger.LogInformation("KSeF incremental sync run {SyncLogId} cancelled by user.", log.Id);
                await MarkRunCancelledSafelyAsync(log.Id, "Synchronizacja została anulowana przez użytkownika.");
                return Result.Success<KsefSyncResultDto?>(new KsefSyncResultDto(
                    log.Id,
                    SyncStatus.Cancelled,
                    0,
                    0,
                    0,
                    0,
                    "Synchronizacja została anulowana przez użytkownika."));
            }

            _logger.LogWarning("KSeF incremental sync run {SyncLogId} was interrupted before completion.", log.Id);
            await MarkRunFailedSafelyAsync(log.Id, "Synchronizacja przyrostowa została przerwana przed zakończeniem.");
            return DomainErrors.KsefApi.SyncFailed("Synchronizacja przyrostowa została przerwana przed zakończeniem.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception while executing KSeF incremental sync run {SyncLogId}.", log.Id);
            await MarkRunFailedSafelyAsync(log.Id, ex.Message);
            return DomainErrors.KsefApi.SyncFailed(ex.Message);
        }
        finally
        {
            UnregisterActiveExecution(log.Id, linkedCts);
            ClearLiveSnapshot();
        }
    }

    public async Task<KsefSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var staleTimeout = _options.GetStaleRunTimeout();

        lock (_snapshotGate)
        {
            if (_liveSnapshot is { IsRunning: true }
                && (utcNow - _liveSnapshotUpdatedAtUtc) <= staleTimeout)
            {
                return _liveSnapshot;
            }
        }

        await CleanupStaleRunsAsync(cancellationToken);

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
        CancellationTokenSource? linkedCts = null;

        try
        {
            if (ConsumeUserCancellation(syncLogId))
            {
                await MarkRunCancelledSafelyAsync(syncLogId, "Synchronizacja została anulowana przez użytkownika.");
                return;
            }

            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            RegisterActiveExecution(syncLogId, linkedCts);

            await using var scope = _scopeFactory.CreateAsyncScope();
            var engine = scope.ServiceProvider.GetRequiredService<KsefSyncEngine>();
            var configRepo = scope.ServiceProvider.GetRequiredService<IKsefConfigurationRepository>();
            var config = await configRepo.GetAsync(linkedCts.Token);

            await engine.ExecuteRunAsync(
                syncLogId,
                updatedLog => UpdateLiveSnapshot(updatedLog, config?.LastSyncedKsefTimestampUtc, isRunning: updatedLog.Status is SyncStatus.Queued or SyncStatus.Running),
                linkedCts.Token,
                ct => TouchRunHeartbeatAsync(syncLogId, ct));
        }
        catch (OperationCanceledException)
        {
            if (ConsumeUserCancellation(syncLogId))
            {
                _logger.LogInformation("KSeF sync worker run {SyncLogId} cancelled by user.", syncLogId);
                await MarkRunCancelledSafelyAsync(syncLogId, "Synchronizacja została anulowana przez użytkownika.");
            }
            else if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("KSeF sync worker cancelled while executing run {SyncLogId}.", syncLogId);
                await MarkRunFailedSafelyAsync(syncLogId, "Synchronizacja została przerwana przez zatrzymanie aplikacji.");
            }
            else
            {
                _logger.LogWarning("KSeF sync worker run {SyncLogId} timed out or cancelled unexpectedly.", syncLogId);
                await MarkRunFailedSafelyAsync(syncLogId, "Synchronizacja została przerwana przed zakończeniem.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception while executing queued KSeF sync run {SyncLogId}.", syncLogId);
            await MarkRunFailedSafelyAsync(syncLogId, ex.Message);
        }
        finally
        {
            UnregisterActiveExecution(syncLogId, linkedCts);
            linkedCts?.Dispose();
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
        var checkNowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var staleTimeout = _options.GetStaleRunTimeout();

        lock (_snapshotGate)
        {
            if (_liveSnapshot is { IsRunning: true }
                && (checkNowUtc - _liveSnapshotUpdatedAtUtc) <= staleTimeout)
            {
                return DomainErrors.KsefApi.SyncAlreadyRunning;
            }
        }

        if (_singleFlightLock.CurrentCount == 0)
        {
            return DomainErrors.KsefApi.SyncAlreadyRunning;
        }

        await CleanupStaleRunsAsync(cancellationToken);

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
            ? PolishTimeHelper.EnsureUtc(config.LastSyncedKsefTimestampUtc.Value).AddMinutes(-overlapMinutes)
            : utcNow.AddDays(-DefaultInitialLookbackDays);

        return (fromUtc, utcNow);
    }

    internal async Task MarkRunFailedSafelyAsync(Guid syncLogId, string errorMessage)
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

    private async Task MarkRunCancelledSafelyAsync(Guid syncLogId, string reason)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var log = await syncLogRepo.GetByIdAsync(syncLogId, CancellationToken.None);
            if (log is not null && log.Status is SyncStatus.Queued or SyncStatus.Running)
            {
                log.MarkCancelled(_timeProvider.GetUtcNow().UtcDateTime, reason);
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to mark KSeF sync run {SyncLogId} as Cancelled.", syncLogId);
        }
    }

    private async Task TouchRunHeartbeatAsync(Guid syncLogId, CancellationToken cancellationToken)
    {
        if (!await _heartbeatLock.WaitAsync(0, cancellationToken))
        {
            return;
        }

        try
        {
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            lock (_snapshotGate)
            {
                if (_activeExecutingRunId == syncLogId)
                {
                    _liveSnapshotUpdatedAtUtc = utcNow;
                }
            }

            await using var scope = _scopeFactory.CreateAsyncScope();
            var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var log = await syncLogRepo.GetByIdAsync(syncLogId, CancellationToken.None);
            if (log is not null && log.Status is SyncStatus.Queued or SyncStatus.Running)
            {
                log.TouchProgress(utcNow);
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed updating KSeF sync heartbeat for run {SyncLogId}.", syncLogId);
        }
        finally
        {
            _heartbeatLock.Release();
        }
    }

    private async Task CleanupStaleRunsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var staleTimeout = _options.GetStaleRunTimeout();
            var staleMinutes = Math.Max(2, _options.StaleRunTimeoutMinutes);
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

            await using var scope = _scopeFactory.CreateAsyncScope();
            var syncLogRepo = scope.ServiceProvider.GetRequiredService<IKsefSyncLogRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var unfinished = await syncLogRepo.GetUnfinishedRunsAsync(cancellationToken);
            if (unfinished.Count == 0)
            {
                return;
            }

            CancellationTokenSource? staleCtsToCancel = null;
            var cleanedIds = new List<Guid>();

            foreach (var run in unfinished)
            {
                var lastProgressUtc = PolishTimeHelper.EnsureUtc(run.UpdatedAtUtc);
                if ((utcNow - lastProgressUtc) <= staleTimeout)
                {
                    continue;
                }

                run.MarkFailed(
                    utcNow,
                    $"Synchronizacja wygasła po przekroczeniu limitu bezczynności ({staleMinutes} min) i została automatycznie zresetowana.");
                cleanedIds.Add(run.Id);

                lock (_snapshotGate)
                {
                    if (_activeExecutingRunId == run.Id && _activeRunCts is not null)
                    {
                        staleCtsToCancel = _activeRunCts;
                    }
                }
            }

            if (cleanedIds.Count > 0)
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);

                if (staleCtsToCancel is not null)
                {
                    try
                    {
                        staleCtsToCancel.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }

                lock (_snapshotGate)
                {
                    if (_liveSnapshot?.ActiveRunId is { } liveId && cleanedIds.Contains(liveId))
                    {
                        _liveSnapshot = null;
                    }
                }

                _logger.LogWarning(
                    "Stale-run watchdog reset {Count} abandoned KSeF sync run(s) exceeding {TimeoutMinutes} min inactivity: {RunIds}.",
                    cleanedIds.Count,
                    staleMinutes,
                    string.Join(", ", cleanedIds));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed running stale KSeF sync watchdog check.");
        }
    }

    private void RegisterActiveExecution(Guid syncLogId, CancellationTokenSource cts)
    {
        lock (_snapshotGate)
        {
            _activeExecutingRunId = syncLogId;
            _activeRunCts = cts;
            _liveSnapshotUpdatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        }
    }

    private void UnregisterActiveExecution(Guid syncLogId, CancellationTokenSource? cts)
    {
        lock (_snapshotGate)
        {
            if (_activeExecutingRunId == syncLogId)
            {
                _activeExecutingRunId = null;
            }

            if (ReferenceEquals(_activeRunCts, cts))
            {
                _activeRunCts = null;
            }

            _userCancelledRunIds.Remove(syncLogId);
        }
    }

    private bool ConsumeUserCancellation(Guid syncLogId)
    {
        lock (_snapshotGate)
        {
            return _userCancelledRunIds.Remove(syncLogId);
        }
    }

    private void UpdateLiveSnapshot(KsefSyncLog log, DateTime? cursorUtc, bool isRunning)
    {
        lock (_snapshotGate)
        {
            if (_userCancelledRunIds.Contains(log.Id))
            {
                _liveSnapshot = null;
                return;
            }

            _liveSnapshotUpdatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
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

    public void Dispose()
    {
        _singleFlightLock.Dispose();
        _heartbeatLock.Dispose();
    }
}
