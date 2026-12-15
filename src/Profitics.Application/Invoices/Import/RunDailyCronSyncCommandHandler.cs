using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Synchronously runs daily incremental KSeF sync (skipping gracefully if KSeF is not configured)
/// followed by overdue invoice status transitions for scale-to-zero cloud cron callers.
/// </summary>
public sealed class RunDailyCronSyncCommandHandler
    : ICommandHandler<RunDailyCronSyncCommand, CronDailySyncResultDto>
{
    private readonly IKsefSyncCoordinator _syncCoordinator;
    private readonly ICommandHandler<RefreshOverdueInvoicesCommand, int> _refreshOverdueHandler;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RunDailyCronSyncCommandHandler> _logger;

    public RunDailyCronSyncCommandHandler(
        IKsefSyncCoordinator syncCoordinator,
        ICommandHandler<RefreshOverdueInvoicesCommand, int> refreshOverdueHandler,
        TimeProvider timeProvider,
        ILogger<RunDailyCronSyncCommandHandler>? logger = null)
    {
        _syncCoordinator = syncCoordinator ?? throw new ArgumentNullException(nameof(syncCoordinator));
        _refreshOverdueHandler = refreshOverdueHandler ?? throw new ArgumentNullException(nameof(refreshOverdueHandler));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? NullLogger<RunDailyCronSyncCommandHandler>.Instance;
    }

    public async Task<Result<CronDailySyncResultDto>> HandleAsync(
        RunDailyCronSyncCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var ksefResult = await _syncCoordinator.RunIncrementalSyncNowAsync(cancellationToken);
        if (ksefResult.IsFailure)
        {
            if (ksefResult.Error.Type == ErrorType.Conflict)
            {
                return ksefResult.Error;
            }

            _logger.LogWarning(
                "Daily cron KSeF sync failed with {ErrorCode}: {ErrorMessage}; proceeding with overdue check.",
                ksefResult.Error.Code,
                ksefResult.Error.Message);
        }

        var overdueResult = await _refreshOverdueHandler.HandleAsync(new RefreshOverdueInvoicesCommand(), cancellationToken);
        if (overdueResult.IsFailure)
        {
            return overdueResult.Error;
        }

        var executedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var ksefSync = ksefResult.IsSuccess ? ksefResult.Value : null;
        var ksefSkipped = ksefResult.IsSuccess && ksefSync is null;

        return Result.Success(new CronDailySyncResultDto(
            ExecutedAtUtc: executedAtUtc,
            KsefExecuted: ksefSync is not null || ksefResult.IsFailure,
            KsefSkipped: ksefSkipped,
            KsefSkipReason: ksefSkipped ? "KsefNotConfigured" : null,
            KsefStatus: ksefSync?.Status ?? (ksefResult.IsFailure ? Domain.Enums.SyncStatus.Failed : null),
            KsefFetchedCount: ksefSync?.FetchedCount ?? 0,
            KsefImportedCount: ksefSync?.ImportedCount ?? 0,
            KsefSkippedDuplicateCount: ksefSync?.SkippedDuplicateCount ?? 0,
            KsefFailedCount: ksefSync?.FailedCount ?? 0,
            OverdueTransitionedCount: overdueResult.Value,
            KsefErrorMessage: ksefSync?.ErrorMessage ?? (ksefResult.IsFailure ? ksefResult.Error.Message : null)));
    }
}
