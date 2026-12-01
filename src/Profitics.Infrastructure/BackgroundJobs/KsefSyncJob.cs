using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Hangfire;
using Microsoft.Extensions.Logging;

namespace Profitics.Infrastructure.BackgroundJobs;

/// <summary>
/// Hangfire recurring background job executing incremental KSeF 2.0 invoice synchronization.
/// </summary>
public sealed class KsefSyncJob
{
    private readonly ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto> _syncHandler;
    private readonly ILogger<KsefSyncJob> _logger;

    public KsefSyncJob(
        ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto> syncHandler,
        ILogger<KsefSyncJob> logger)
    {
        _syncHandler = syncHandler;
        _logger = logger;
    }

    [DisableConcurrentExecution(300)]
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Executing scheduled Hangfire KSeF sync job.");

        var result = await _syncHandler.HandleAsync(new SyncKsefInvoicesCommand(), cancellationToken);
        if (result.IsFailure)
        {
            _logger.LogWarning(
                "Scheduled KSeF sync completed with failure ({ErrorCode}): {ErrorMessage}.",
                result.Error.Code,
                result.Error.Message);
            return;
        }

        var summary = result.Value;
        _logger.LogInformation(
            "Scheduled KSeF sync finished with status {Status}: fetched={Fetched}, imported={Imported}, skipped={Skipped}, failed={Failed}.",
            summary.Status,
            summary.FetchedCount,
            summary.ImportedCount,
            summary.SkippedDuplicateCount,
            summary.FailedCount);
    }
}
