using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Import;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.Infrastructure.Ksef;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefSyncCoordinatorAndWorkerTests
{
    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-06")]
    public async Task KsefSyncJob_AndCoordinator_WhenAutoSyncDisabled_SkipsWithoutQueryingKsef()
    {
        // UT-SYNC-09
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var disabledConfig = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            "enc-token",
            "1234",
            null,
            null,
            autoSyncEnabled: false,
            syncIntervalMinutes: 15,
            utcNow).Value;
        disabledConfig.MarkConnected(utcNow);

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(disabledConfig);
        var ksefClient = Substitute.For<IKsefClient>();

        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        services.AddScoped(_ => Substitute.For<IKsefSyncLogRepository>());
        services.AddScoped(_ => Substitute.For<IInvoiceRepository>());
        services.AddScoped(_ => Substitute.For<IUnitOfWork>());
        services.AddScoped(_ => ksefClient);
        services.AddScoped(_ => Substitute.For<Profitics.Application.Common.Messaging.ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>());
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddSingleton(Options.Create(new KsefOptions()));
        services.AddLogging();
        services.AddScoped<KsefSyncEngine>();

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        var job = new KsefSyncJob(coordinator, NullLogger<KsefSyncJob>.Instance);
        await job.ExecuteAsync();

        await ksefClient.DidNotReceive().QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-07")]
    public async Task Coordinator_WhenRunAlreadyActive_ReturnsConflictError()
    {
        // UT-SYNC-10
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var config = KsefConfiguration.Create(
            "9990000089", KsefEnvironment.Test, KsefAuthMode.Token,
            "enc-token", "1234", null, null, true, 15, utcNow).Value;
        config.MarkConnected(utcNow);

        var activeLog = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, utcNow.AddDays(-30), utcNow, 1, utcNow);
        activeLog.MarkRunning(utcNow);

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(activeLog);

        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => Substitute.For<IUnitOfWork>());

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        var result = await coordinator.EnqueueIncrementalAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Code.Should().Be(DomainErrors.KsefApi.SyncAlreadyRunning.Code);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-01")]
    public async Task StartKsefBackfillCommandHandler_AndCoordinator_ValidatesDateRange730DaysAndNotConfigured()
    {
        // UT-SYNC-11
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns((KsefConfiguration?)null);

        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        services.AddScoped(_ => Substitute.For<IKsefSyncLogRepository>());
        services.AddScoped(_ => Substitute.For<IUnitOfWork>());

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        var sut = new StartKsefBackfillCommandHandler(coordinator);

        // Inverted range
        var inverted = await sut.HandleAsync(new StartKsefBackfillCommand(utcNow, utcNow.AddDays(-1)));
        inverted.IsFailure.Should().BeTrue();
        inverted.Error.Code.Should().Be("KsefApi.InvalidDateRange");

        // > 730 days rejected
        var tooLong = await sut.HandleAsync(new StartKsefBackfillCommand(utcNow.AddDays(-731), utcNow));
        tooLong.IsFailure.Should().BeTrue();
        tooLong.Error.Code.Should().Be("KsefApi.InvalidDateRange");

        // NotConfigured rejected
        var notConfigured = await sut.HandleAsync(new StartKsefBackfillCommand(utcNow.AddDays(-30), utcNow));
        notConfigured.IsFailure.Should().BeTrue();
        notConfigured.Error.Code.Should().Be(DomainErrors.KsefApi.NotConfigured.Code);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-03")]
    public async Task KsefSyncBackgroundWorker_StartupRecovery_ResumesBackfillUpTo3TimesAndFailsInterruptedIncremental()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var resumableBackfill = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, utcNow.AddDays(-60), utcNow, 2, utcNow.AddMinutes(-5));
        resumableBackfill.MarkRunning(utcNow.AddMinutes(-4));

        var exhaustedBackfill = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, utcNow.AddDays(-60), utcNow, 2, utcNow.AddMinutes(-20));
        exhaustedBackfill.IncrementResumeAttempt(utcNow.AddMinutes(-15));
        exhaustedBackfill.IncrementResumeAttempt(utcNow.AddMinutes(-10));
        exhaustedBackfill.IncrementResumeAttempt(utcNow.AddMinutes(-5));
        exhaustedBackfill.MarkRunning(utcNow.AddMinutes(-4));

        var interruptedIncremental = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, utcNow.AddHours(-1), utcNow, 1, utcNow.AddMinutes(-3));
        interruptedIncremental.MarkRunning(utcNow.AddMinutes(-2));

        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<KsefSyncLog> { resumableBackfill, exhaustedBackfill, interruptedIncremental });
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var services = new ServiceCollection();
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => unitOfWork);

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        using var worker = new KsefSyncBackgroundWorker(
            coordinator,
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            NullLogger<KsefSyncBackgroundWorker>.Instance);

        await worker.RecoverUnfinishedRunsAsync(CancellationToken.None);

        resumableBackfill.Status.Should().Be(SyncStatus.Queued);
        resumableBackfill.ResumeAttemptCount.Should().Be(1);

        exhaustedBackfill.Status.Should().Be(SyncStatus.Failed);
        exhaustedBackfill.ErrorMessage.Should().Contain("3");

        interruptedIncremental.Status.Should().Be(SyncStatus.Failed);
        interruptedIncremental.ErrorMessage.Should().Contain("restart");

        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-06")]
    public void HangfireKsefScheduleUpdater_ConvertsIntervalsToValidCronExpressions()
    {
        HangfireKsefScheduleUpdater.ConvertIntervalToCron(15).Should().Be("*/15 * * * *");
        HangfireKsefScheduleUpdater.ConvertIntervalToCron(120).Should().Be("0 */2 * * *");
        HangfireKsefScheduleUpdater.ConvertIntervalToCron(1440).Should().Be("0 0 * * *");
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-02")]
    public async Task UT_KSEF_FIX_02_TryRunScheduledIncrementalAsync_WhenEngineThrowsUnhandledException_MarksRunFailedAndReleasesLock()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var config = KsefConfiguration.Create(
            "8982334355", KsefEnvironment.Production, KsefAuthMode.Token,
            "enc-token", "1234", null, null, autoSyncEnabled: true, syncIntervalMinutes: 15, utcNow).Value;
        config.MarkConnected(utcNow);

        var logs = new Dictionary<Guid, KsefSyncLog>();
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.Values.Where(l => l.Status is SyncStatus.Queued or SyncStatus.Running).ToList());
        syncLogRepo.GetActiveAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.Values.FirstOrDefault(l => l.Status is SyncStatus.Queued or SyncStatus.Running));
        syncLogRepo.AddAsync(Arg.Any<KsefSyncLog>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var log = ci.Arg<KsefSyncLog>();
                logs[log.Id] = log;
                return Task.CompletedTask;
            });
        syncLogRepo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => logs.TryGetValue(ci.Arg<Guid>(), out var log) ? log : null);

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var ksefClient = Substitute.For<IKsefClient>();
        ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>>>(_ =>
                throw new InvalidOperationException("Simulated concurrent DbContext crash"));

        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => Substitute.For<IInvoiceRepository>());
        services.AddScoped(_ => Substitute.For<IUnitOfWork>());
        services.AddScoped(_ => ksefClient);
        services.AddScoped(_ => Substitute.For<Profitics.Application.Common.Messaging.ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>());
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddSingleton(Options.Create(new KsefOptions()));
        services.AddLogging();
        services.AddScoped<KsefSyncEngine>();

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        await coordinator.TryRunScheduledIncrementalAsync();

        logs.Should().ContainSingle();
        var log = logs.Values.Single();
        log.Status.Should().Be(SyncStatus.Failed);
        log.ErrorMessage.Should().Contain("Simulated concurrent DbContext crash");
        log.CompletedAtUtc.Should().NotBeNull();

        var status = await coordinator.GetStatusAsync();
        status.IsRunning.Should().BeFalse();

        // Single-flight lock must be released so a follow-up enqueue succeeds
        var enqueueNext = await coordinator.EnqueueIncrementalAsync();
        enqueueNext.IsSuccess.Should().BeTrue();
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-02")]
    public async Task UT_KSEF_FIX_03_KsefSyncBackgroundWorker_WhenFirstQueuedRunThrows_SurvivesAndProcessesNextRun()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var config = KsefConfiguration.Create(
            "8982334355", KsefEnvironment.Production, KsefAuthMode.Token,
            "enc-token", "1234", null, null, autoSyncEnabled: true, syncIntervalMinutes: 15, utcNow).Value;
        config.MarkConnected(utcNow);

        var logs = new Dictionary<Guid, KsefSyncLog>();
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.Values.Where(l => l.Status is SyncStatus.Queued or SyncStatus.Running).ToList());
        syncLogRepo.GetActiveAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.Values.FirstOrDefault(l => l.Status is SyncStatus.Queued or SyncStatus.Running));
        syncLogRepo.AddAsync(Arg.Any<KsefSyncLog>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var log = ci.Arg<KsefSyncLog>();
                logs[log.Id] = log;
                return Task.CompletedTask;
            });
        syncLogRepo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => logs.TryGetValue(ci.Arg<Guid>(), out var log) ? log : null);

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var queryAttempt = 0;
        var ksefClient = Substitute.For<IKsefClient>();
        ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (Interlocked.Increment(ref queryAttempt) == 1)
                {
                    throw new InvalidOperationException("Unhandled worker crash on run 1");
                }

                return Task.FromResult(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()));
            });

        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => Substitute.For<IInvoiceRepository>());
        services.AddScoped(_ => Substitute.For<IUnitOfWork>());
        services.AddScoped(_ => ksefClient);
        services.AddScoped(_ => Substitute.For<Profitics.Application.Common.Messaging.ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>());
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddSingleton(Options.Create(new KsefOptions()));
        services.AddLogging();
        services.AddScoped<KsefSyncEngine>();

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        using var worker = new KsefSyncBackgroundWorker(
            coordinator,
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            NullLogger<KsefSyncBackgroundWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);

        try
        {
            var first = await coordinator.EnqueueIncrementalAsync();
            first.IsSuccess.Should().BeTrue();

            for (var i = 0; i < 40 && logs.Values.All(l => l.Status != SyncStatus.Failed); i++)
            {
                await Task.Delay(25);
            }

            logs.Values.Should().ContainSingle(l => l.Status == SyncStatus.Failed && l.ErrorMessage!.Contains("Unhandled worker crash"));

            var second = await coordinator.EnqueueIncrementalAsync();
            second.IsSuccess.Should().BeTrue();

            for (var i = 0; i < 40 && logs.Values.All(l => l.Status != SyncStatus.Succeeded); i++)
            {
                await Task.Delay(25);
            }

            logs.Values.Should().ContainSingle(l => l.Status == SyncStatus.Succeeded);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-02")]
    public async Task UT_KSEF_FIX_04_StartupRecovery_MarksBothOrphanedQueuedAndRunningIncrementalRunsAsFailed()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var orphanedQueuedIncremental = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, utcNow.AddHours(-2), utcNow, 1, utcNow.AddMinutes(-8));
        var orphanedRunningIncremental = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, utcNow.AddHours(-1), utcNow, 1, utcNow.AddMinutes(-5));
        orphanedRunningIncremental.MarkRunning(utcNow.AddMinutes(-4));

        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(new List<KsefSyncLog> { orphanedQueuedIncremental, orphanedRunningIncremental });
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var services = new ServiceCollection();
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => unitOfWork);

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        using var worker = new KsefSyncBackgroundWorker(
            coordinator,
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            NullLogger<KsefSyncBackgroundWorker>.Instance);

        await worker.RecoverUnfinishedRunsAsync(CancellationToken.None);

        orphanedQueuedIncremental.Status.Should().Be(SyncStatus.Failed);
        orphanedQueuedIncremental.ErrorMessage.Should().Contain("restart");
        orphanedRunningIncremental.Status.Should().Be(SyncStatus.Failed);
        orphanedRunningIncremental.ErrorMessage.Should().Contain("restart");
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-03")]
    public async Task UT_KSEF_FIX_05_StaleRunWatchdog_WhenRunExceedsTimeoutWithoutHeartbeat_MarksFailedAndUnblocks()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero));
        var startUtc = fakeTime.GetUtcNow().UtcDateTime;

        var config = KsefConfiguration.Create(
            "8982334355", KsefEnvironment.Production, KsefAuthMode.Token,
            "enc-token", "1234", null, null, autoSyncEnabled: true, syncIntervalMinutes: 15, startUtc).Value;
        config.MarkConnected(startUtc);

        var staleRun = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, startUtc.AddDays(-30), startUtc, 1, startUtc);
        staleRun.MarkRunning(startUtc);

        var logs = new List<KsefSyncLog> { staleRun };
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.Where(l => l.Status is SyncStatus.Queued or SyncStatus.Running).ToList());
        syncLogRepo.GetActiveAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.FirstOrDefault(l => l.Status is SyncStatus.Queued or SyncStatus.Running));
        syncLogRepo.AddAsync(Arg.Any<KsefSyncLog>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                logs.Add(ci.Arg<KsefSyncLog>());
                return Task.CompletedTask;
            });

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => unitOfWork);

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions { StaleRunTimeoutMinutes = 10 }),
            NullLogger<KsefSyncCoordinator>.Instance);

        // Before timeout -> still active
        (await coordinator.GetStatusAsync()).IsRunning.Should().BeTrue();

        // Advance past 10-minute stale timeout without heartbeat
        fakeTime.Advance(TimeSpan.FromMinutes(11));

        var statusAfterTimeout = await coordinator.GetStatusAsync();
        statusAfterTimeout.IsRunning.Should().BeFalse();
        staleRun.Status.Should().Be(SyncStatus.Failed);
        staleRun.ErrorMessage.Should().Contain("10 min");

        var nextEnqueue = await coordinator.EnqueueIncrementalAsync();
        nextEnqueue.IsSuccess.Should().BeTrue();
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-04")]
    public async Task UT_KSEF_FIX_06_CancelActiveRunAsync_MarksUnfinishedRunsCancelledAndUnblocksPanel()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero));
        var utcNow = fakeTime.GetUtcNow().UtcDateTime;

        var activeRun = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, utcNow.AddDays(-60), utcNow, 2, utcNow);
        activeRun.MarkRunning(utcNow);

        var logs = new List<KsefSyncLog> { activeRun };
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.Where(l => l.Status is SyncStatus.Queued or SyncStatus.Running).ToList());
        syncLogRepo.GetActiveAsync(Arg.Any<CancellationToken>())
            .Returns(_ => logs.FirstOrDefault(l => l.Status is SyncStatus.Queued or SyncStatus.Running));

        var unitOfWork = Substitute.For<IUnitOfWork>();
        var services = new ServiceCollection();
        services.AddScoped(_ => Substitute.For<IKsefConfigurationRepository>());
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => unitOfWork);

        using var sp = services.BuildServiceProvider();
        using var coordinator = new KsefSyncCoordinator(
            sp.GetRequiredService<IServiceScopeFactory>(),
            fakeTime,
            Options.Create(new KsefOptions()),
            NullLogger<KsefSyncCoordinator>.Instance);

        var handler = new CancelKsefSyncCommandHandler(coordinator);
        var cancelResult = await handler.HandleAsync(new CancelKsefSyncCommand());

        cancelResult.IsSuccess.Should().BeTrue();
        cancelResult.Value.IsRunning.Should().BeFalse();
        activeRun.Status.Should().Be(SyncStatus.Cancelled);
        activeRun.ErrorMessage.Should().Contain("anulowana");
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
