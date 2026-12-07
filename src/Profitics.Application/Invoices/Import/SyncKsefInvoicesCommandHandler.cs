using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Orchestrates incremental KSeF 2.0 invoice synchronization with a 5-minute overlap safety buffer.
/// </summary>
public sealed class SyncKsefInvoicesCommandHandler
    : ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto>
{
    public const int OverlapBufferMinutes = 5;
    public const int InitialLookbackDays = 30;

    private readonly IKsefClient _ksefClient;
    private readonly IKsefSyncLogRepository _syncLogRepository;
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _uploadHandler;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SyncKsefInvoicesCommandHandler> _logger;
    private readonly IKsefConfigurationRepository? _configRepository;

    public SyncKsefInvoicesCommandHandler(
        IKsefClient ksefClient,
        IKsefSyncLogRepository syncLogRepository,
        ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> uploadHandler,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<SyncKsefInvoicesCommandHandler> logger,
        IKsefConfigurationRepository? configRepository = null)
    {
        _ksefClient = ksefClient;
        _syncLogRepository = syncLogRepository;
        _uploadHandler = uploadHandler;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
        _configRepository = configRepository;
    }

    public async Task<Result<KsefSyncResultDto>> HandleAsync(
        SyncKsefInvoicesCommand command,
        CancellationToken cancellationToken = default)
    {
        if (_configRepository is not null)
        {
            var config = await _configRepository.GetAsync(cancellationToken);
            if (config is null || (config.ConnectionStatus == KsefConnectionStatus.NotConfigured && !config.HasStoredCredentials()))
            {
                return DomainErrors.KsefApi.NotConfigured;
            }
        }

        var startedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var syncLog = KsefSyncLog.Start(startedAtUtc);

        var lastSuccessfulSyncUtc = await _syncLogRepository.GetLastSuccessfulSyncUtcAsync(cancellationToken);
        var sinceUtc = command.OverrideFromUtc
            ?? (lastSuccessfulSyncUtc ?? startedAtUtc.AddDays(-InitialLookbackDays)).AddMinutes(-OverlapBufferMinutes);
        var untilUtc = command.OverrideToUtc ?? startedAtUtc;

        _logger.LogInformation(
            "Starting KSeF 2.0 sync window from {SinceUtc:O} to {UntilUtc:O}.",
            sinceUtc,
            untilUtc);

        var fetchResult = await _ksefClient.FetchIncomingInvoicesAsync(sinceUtc, untilUtc, cancellationToken);
        if (fetchResult.IsFailure)
        {
            var failedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
            syncLog.Complete(
                failedAtUtc,
                SyncStatus.Failed,
                0,
                0,
                0,
                fetchResult.Error.Message);

            await _syncLogRepository.AddAsync(syncLog, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogWarning(
                "KSeF 2.0 sync {SyncLogId} failed during fetch: {ErrorCode} - {ErrorMessage}.",
                syncLog.Id,
                fetchResult.Error.Code,
                fetchResult.Error.Message);

            return fetchResult.Error;
        }

        var fetchedInvoices = fetchResult.Value;
        var importedCount = 0;
        var skippedDuplicateCount = 0;
        var failedCount = 0;
        var itemErrors = new List<string>();

        foreach (var fetched in fetchedInvoices)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName = string.IsNullOrWhiteSpace(fetched.KsefNumber)
                ? "ksef-invoice.xml"
                : $"{fetched.KsefNumber}.xml";

            var uploadResult = await _uploadHandler.HandleAsync(
                new UploadInvoiceXmlCommand(
                    fileName,
                    fetched.RawXmlBytes,
                    fetched.KsefNumber,
                    IngestionSource.KsefApi),
                cancellationToken);

            if (uploadResult.IsSuccess)
            {
                importedCount++;
            }
            else if (uploadResult.Error.Type == ErrorType.Conflict)
            {
                skippedDuplicateCount++;
            }
            else
            {
                failedCount++;
                itemErrors.Add($"{fetched.KsefNumber}: {uploadResult.Error.Code} - {uploadResult.Error.Message}");
            }
        }

        var status = failedCount == 0
            ? SyncStatus.Succeeded
            : importedCount > 0 || skippedDuplicateCount > 0
                ? SyncStatus.PartiallyFailed
                : SyncStatus.Failed;

        var combinedError = itemErrors.Count > 0
            ? string.Join("; ", itemErrors)
            : null;

        var completedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        syncLog.Complete(
            completedAtUtc,
            status,
            fetchedInvoices.Count,
            importedCount,
            skippedDuplicateCount,
            combinedError);

        await _syncLogRepository.AddAsync(syncLog, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Completed KSeF 2.0 sync {SyncLogId} with status {Status}: fetched={Fetched}, imported={Imported}, skipped={Skipped}, failed={Failed}.",
            syncLog.Id,
            status,
            fetchedInvoices.Count,
            importedCount,
            skippedDuplicateCount,
            failedCount);

        return new KsefSyncResultDto(
            syncLog.Id,
            status,
            fetchedInvoices.Count,
            importedCount,
            skippedDuplicateCount,
            failedCount,
            syncLog.ErrorMessage);
    }
}
