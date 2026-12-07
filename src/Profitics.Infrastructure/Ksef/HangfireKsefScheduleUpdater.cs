using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Profitics.Application.Common.Interfaces;
using Profitics.Infrastructure.BackgroundJobs;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Synchronizes the Hangfire recurring KSeF polling schedule when configuration settings change.
/// </summary>
public sealed class HangfireKsefScheduleUpdater : IKsefScheduleUpdater
{
    public const string JobId = "ksef-sync-job";

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<HangfireKsefScheduleUpdater> _logger;

    public HangfireKsefScheduleUpdater(
        IServiceProvider serviceProvider,
        ILogger<HangfireKsefScheduleUpdater> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public void SyncSchedule(bool autoSyncEnabled, int syncIntervalMinutes)
    {
        var recurringJobManager = _serviceProvider.GetService<IRecurringJobManager>();
        if (recurringJobManager is null)
        {
            return;
        }

        var cron = ConvertIntervalToCron(syncIntervalMinutes);
        recurringJobManager.AddOrUpdate<KsefSyncJob>(
            JobId,
            job => job.ExecuteAsync(CancellationToken.None),
            cron);

        _logger.LogInformation(
            "Updated Hangfire KSeF recurring schedule ({JobId}) to '{Cron}' (AutoSyncEnabled={AutoSyncEnabled}).",
            JobId,
            cron,
            autoSyncEnabled);
    }

    public static string ConvertIntervalToCron(int intervalMinutes)
    {
        var clamped = Math.Clamp(intervalMinutes, 5, 1440);
        if (clamped < 60)
        {
            return $"*/{clamped} * * * *";
        }

        if (clamped < 1440)
        {
            var hours = Math.Max(1, clamped / 60);
            return $"0 */{hours} * * *";
        }

        return "0 0 * * *";
    }
}
