using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Executes a persisted KSeF synchronization run chunk-by-chunk with metadata-first batch deduplication,
/// bounded concurrent XML downloads, per-invoice error isolation, checkpoints, and monotonic cursor updates.
/// </summary>
public sealed class KsefSyncEngine
{
    private readonly IKsefClient _ksefClient;
    private readonly IKsefConfigurationRepository _configRepository;
    private readonly IKsefSyncLogRepository _syncLogRepository;
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _uploadHandler;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly KsefOptions _options;
    private readonly ILogger<KsefSyncEngine> _logger;

    public KsefSyncEngine(
        IKsefClient ksefClient,
        IKsefConfigurationRepository configRepository,
        IKsefSyncLogRepository syncLogRepository,
        IInvoiceRepository invoiceRepository,
        ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> uploadHandler,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        IOptions<KsefOptions> options,
        ILogger<KsefSyncEngine> logger)
    {
        _ksefClient = ksefClient;
        _configRepository = configRepository;
        _syncLogRepository = syncLogRepository;
        _invoiceRepository = invoiceRepository;
        _uploadHandler = uploadHandler;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<Result<KsefSyncLogDto>> ExecuteRunAsync(
        Guid syncLogId,
        Action<KsefSyncLog>? onProgressChanged = null,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? onHeartbeat = null)
    {
        using var heartbeatScope = KsefSyncHeartbeatContext.Push(onHeartbeat);

        var log = await _syncLogRepository.GetByIdAsync(syncLogId, cancellationToken);
        if (log is null)
        {
            return new Error("KsefSync.LogNotFound", $"Sync run '{syncLogId}' was not found.", ErrorType.NotFound);
        }

        if (log.Status is not (SyncStatus.Queued or SyncStatus.Running))
        {
            _logger.LogInformation(
                "Skipping KSeF sync run {SyncLogId} because its status is already {Status}.",
                log.Id,
                log.Status);
            onProgressChanged?.Invoke(log);
            return Result.Success(ToDto(log));
        }

        var config = await _configRepository.GetAsync(cancellationToken);
        if (config is null || (config.ConnectionStatus == KsefConnectionStatus.NotConfigured && !config.HasStoredCredentials()))
        {
            var failedAt = _timeProvider.GetUtcNow().UtcDateTime;
            log.MarkFailed(failedAt, DomainErrors.KsefApi.NotConfigured.Message);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            onProgressChanged?.Invoke(log);
            return DomainErrors.KsefApi.NotConfigured;
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        log.MarkRunning(nowUtc);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        onProgressChanged?.Invoke(log);

        var requestedFromUtc = log.RequestedFromUtc ?? nowUtc.AddDays(-30);
        var requestedToUtc = log.RequestedToUtc ?? nowUtc;
        var resumeFromUtc = log.LastCompletedChunkEndUtc.HasValue && log.LastCompletedChunkEndUtc.Value > requestedFromUtc
            ? log.LastCompletedChunkEndUtc.Value
            : requestedFromUtc;

        var remainingChunks = KsefDateWindowChunker.Split(resumeFromUtc, requestedToUtc);
        var maxConcurrency = Math.Clamp(_options.MaxConcurrentXmlDownloads, 1, 4);

        foreach (var (chunkFromUtc, chunkToUtc) in remainingChunks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunkStartUtc = _timeProvider.GetUtcNow().UtcDateTime;
            log.BeginChunk(chunkFromUtc, chunkToUtc, chunkStartUtc);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            onProgressChanged?.Invoke(log);

            var metadataResult = await _ksefClient.QueryInvoiceMetadataAsync(chunkFromUtc, chunkToUtc, cancellationToken);
            if (metadataResult.IsFailure)
            {
                var failedAt = _timeProvider.GetUtcNow().UtcDateTime;
                config.MarkError(metadataResult.Error.Message, failedAt);
                await _configRepository.UpsertAsync(config, cancellationToken);
                log.MarkFailed(failedAt, metadataResult.Error.Message);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                onProgressChanged?.Invoke(log);

                _logger.LogWarning(
                    "KSeF sync {SyncLogId} ({Mode}) aborted on chunk {From:O}..{To:O}: {ErrorCode} - {ErrorMessage}.",
                    log.Id,
                    log.Mode,
                    chunkFromUtc,
                    chunkToUtc,
                    metadataResult.Error.Code,
                    metadataResult.Error.Message);

                return metadataResult.Error;
            }

            var metadataItems = metadataResult.Value;
            var existingKsefNumbers = metadataItems.Count > 0
                ? await _invoiceRepository.GetExistingKsefNumbersAsync(
                    metadataItems.Select(m => m.KsefNumber),
                    cancellationToken)
                : new HashSet<string>(StringComparer.Ordinal);

            var missingItems = metadataItems
                .Where(m => !existingKsefNumbers.Contains(m.KsefNumber))
                .ToList();

            var skippedCount = metadataItems.Count - missingItems.Count;
            var importedCount = 0;
            var failedCount = 0;
            var chunkErrors = new List<string>();
            DateTime? earliestFailedTimestampUtc = null;
            DateTime? latestSucceededTimestampUtc = null;

            if (missingItems.Count > 0)
            {
                var downloadResults = await DownloadMissingXmlsBoundedAsync(
                    missingItems,
                    maxConcurrency,
                    cancellationToken);

                var authFailure = downloadResults
                    .FirstOrDefault(r => r.XmlResult.IsFailure && r.XmlResult.Error.Code == "KsefApi.AuthenticationFailed");

                if (authFailure is not null)
                {
                    var failedAt = _timeProvider.GetUtcNow().UtcDateTime;
                    var authError = authFailure.XmlResult.Error;
                    config.MarkError(authError.Message, failedAt);
                    await _configRepository.UpsertAsync(config, cancellationToken);
                    log.MarkFailed(failedAt, authError.Message);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                    onProgressChanged?.Invoke(log);
                    return authError;
                }

                // Sequential EF Core persistence to protect AppDbContext thread safety and isolate item errors.
                var processedSinceHeartbeat = 0;
                foreach (var downloaded in downloadResults)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processedSinceHeartbeat++;
                    if (processedSinceHeartbeat % 10 == 0)
                    {
                        await KsefSyncHeartbeatContext.BeatAsync(cancellationToken);
                    }

                    if (downloaded.XmlResult.IsFailure)
                    {
                        failedCount++;
                        var errorMsg = $"{downloaded.Metadata.KsefNumber}: {downloaded.XmlResult.Error.Code} - {downloaded.XmlResult.Error.Message}";
                        chunkErrors.Add(errorMsg);
                        earliestFailedTimestampUtc = MinNullable(earliestFailedTimestampUtc, downloaded.Metadata.InvoicingTimestampUtc);
                        _logger.LogWarning("Failed downloading KSeF XML {KsefNumber}: {Error}.", downloaded.Metadata.KsefNumber, downloaded.XmlResult.Error.Message);
                        continue;
                    }

                    var uploadResult = await _uploadHandler.HandleAsync(
                        new UploadInvoiceXmlCommand(
                            $"{downloaded.Metadata.KsefNumber}.xml",
                            downloaded.XmlResult.Value,
                            downloaded.Metadata.KsefNumber,
                            IngestionSource.KsefApi),
                        cancellationToken);

                    if (uploadResult.IsSuccess)
                    {
                        importedCount++;
                        latestSucceededTimestampUtc = MaxNullable(latestSucceededTimestampUtc, downloaded.Metadata.InvoicingTimestampUtc);
                    }
                    else if (uploadResult.Error.Type == ErrorType.Conflict)
                    {
                        skippedCount++;
                        latestSucceededTimestampUtc = MaxNullable(latestSucceededTimestampUtc, downloaded.Metadata.InvoicingTimestampUtc);
                    }
                    else
                    {
                        failedCount++;
                        var errorMsg = $"{downloaded.Metadata.KsefNumber}: {uploadResult.Error.Code} - {uploadResult.Error.Message}";
                        chunkErrors.Add(errorMsg);
                        earliestFailedTimestampUtc = MinNullable(earliestFailedTimestampUtc, downloaded.Metadata.InvoicingTimestampUtc);
                        _logger.LogWarning("Failed ingesting KSeF XML {KsefNumber}: {Error}.", downloaded.Metadata.KsefNumber, uploadResult.Error.Message);
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var checkpointUtc = _timeProvider.GetUtcNow().UtcDateTime;
            var chunkErrorSummary = chunkErrors.Count > 0 ? string.Join("; ", chunkErrors) : null;

            log.RecordChunkCheckpoint(
                chunkToUtc,
                metadataItems.Count,
                importedCount,
                skippedCount,
                failedCount,
                chunkErrorSummary,
                checkpointUtc);

            UpdateCursorAfterChunk(
                config,
                log.Mode,
                chunkToUtc,
                metadataItems,
                failedCount,
                earliestFailedTimestampUtc,
                latestSucceededTimestampUtc,
                checkpointUtc);

            await _configRepository.UpsertAsync(config, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            onProgressChanged?.Invoke(log);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var completedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var finalStatus = log.FailedCount == 0
            ? SyncStatus.Succeeded
            : log.ImportedCount > 0 || log.SkippedDuplicateCount > 0
                ? SyncStatus.PartiallyFailed
                : SyncStatus.Failed;

        log.CompleteRun(completedAtUtc, finalStatus, log.ErrorMessage);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        onProgressChanged?.Invoke(log);

        _logger.LogInformation(
            "Completed KSeF sync {SyncLogId} ({Mode}) with status {Status}: chunks={Completed}/{Total}, fetched={Fetched}, imported={Imported}, skipped={Skipped}, failed={Failed}.",
            log.Id,
            log.Mode,
            finalStatus,
            log.CompletedChunks,
            log.TotalChunks,
            log.FetchedCount,
            log.ImportedCount,
            log.SkippedDuplicateCount,
            log.FailedCount);

        return Result.Success(ToDto(log));
    }

    private async Task<List<DownloadedXmlItem>> DownloadMissingXmlsBoundedAsync(
        IReadOnlyList<KsefInvoiceMetadataDto> missingItems,
        int maxConcurrency,
        CancellationToken cancellationToken)
    {
        var results = new List<DownloadedXmlItem>(missingItems.Count);
        var batchSize = Math.Max(maxConcurrency * 4, 8);
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        foreach (var batch in missingItems.Chunk(batchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var tasks = batch.Select(async item =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    var xmlResult = await _ksefClient.DownloadInvoiceXmlAsync(item.KsefNumber, cancellationToken);
                    return new DownloadedXmlItem(item, xmlResult);
                }
                finally
                {
                    gate.Release();
                }
            });

            var batchResults = await Task.WhenAll(tasks);
            results.AddRange(batchResults);
            await KsefSyncHeartbeatContext.BeatAsync(cancellationToken);
        }

        return results;
    }

    private static void UpdateCursorAfterChunk(
        KsefConfiguration config,
        KsefSyncMode mode,
        DateTime chunkToUtc,
        IReadOnlyList<KsefInvoiceMetadataDto> metadataItems,
        int failedCount,
        DateTime? earliestFailedTimestampUtc,
        DateTime? latestSucceededTimestampUtc,
        DateTime utcNow)
    {
        if (failedCount == 0)
        {
            var maxMetadataTs = metadataItems.Count > 0
                ? metadataItems.Max(x => x.InvoicingTimestampUtc)
                : chunkToUtc;
            var safeCandidate = maxMetadataTs > chunkToUtc ? chunkToUtc : maxMetadataTs;
            if (safeCandidate > utcNow)
            {
                safeCandidate = utcNow;
            }

            config.AdvanceSyncCursor(safeCandidate, utcNow);
            return;
        }

        if (mode == KsefSyncMode.Incremental && earliestFailedTimestampUtc.HasValue)
        {
            // Never advance past an unrecovered failure in incremental mode; allow overlap retry.
            if (latestSucceededTimestampUtc.HasValue && latestSucceededTimestampUtc.Value < earliestFailedTimestampUtc.Value)
            {
                config.AdvanceSyncCursor(latestSucceededTimestampUtc.Value, utcNow);
            }
            else
            {
                var safeBeforeFailure = earliestFailedTimestampUtc.Value.AddMilliseconds(-1);
                if (config.LastSyncedKsefTimestampUtc.HasValue && safeBeforeFailure > config.LastSyncedKsefTimestampUtc.Value)
                {
                    config.AdvanceSyncCursor(safeBeforeFailure, utcNow);
                }
            }
        }
    }

    internal static KsefSyncLogDto ToDto(KsefSyncLog log) => new(
        log.Id,
        log.StartedAtUtc,
        log.CompletedAtUtc,
        log.Status,
        log.FetchedCount,
        log.ImportedCount,
        log.SkippedDuplicateCount,
        log.ErrorMessage,
        log.Mode,
        log.RequestedFromUtc,
        log.RequestedToUtc,
        log.CurrentChunkFromUtc,
        log.CurrentChunkToUtc,
        log.TotalChunks,
        log.CompletedChunks,
        log.FailedCount,
        log.ResumeAttemptCount);

    private static DateTime? MinNullable(DateTime? current, DateTime candidate) =>
        current.HasValue && current.Value <= candidate ? current : candidate;

    private static DateTime? MaxNullable(DateTime? current, DateTime candidate) =>
        current.HasValue && current.Value >= candidate ? current : candidate;

    private sealed record DownloadedXmlItem(KsefInvoiceMetadataDto Metadata, Result<byte[]> XmlResult);
}
