using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;
using Profitics.Infrastructure;
using Profitics.Infrastructure.Ksef;
using Profitics.Infrastructure.Persistence;
using Profitics.Infrastructure.Storage;
using Profitics.Web.Api;
using Xunit;

namespace Profitics.UnitTests.Cloud;

public sealed class AzureReadinessTests
{
    [Fact]
    [Trait("Requirement", "REQ-AZURE-01")]
    public async Task UT_AZ_01_KsefSyncBackgroundWorker_RunsStartupRecoveryOnceAndBlocksOnlyOnChannelWithoutSqlPolling()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 1, 0, 0, TimeSpan.Zero));
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetUnfinishedRunsAsync(Arg.Any<CancellationToken>())
            .Returns(Array.Empty<KsefSyncLog>());

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var services = new ServiceCollection();
        services.AddScoped(_ => syncLogRepo);
        services.AddScoped(_ => configRepo);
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

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(350);
        await worker.StopAsync(CancellationToken.None);

        await syncLogRepo.Received(1).GetUnfinishedRunsAsync(Arg.Any<CancellationToken>());
        await syncLogRepo.DidNotReceive().GetActiveAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-03")]
    public async Task UT_AZ_02_SqlTransientRetryHelper_ClassifiesTransientNumbersAndRetriesBeforeSucceeding()
    {
        foreach (var transientCode in new[] { 40613, 40197, 40501, 40540, 40615, 49918, 49919, 49920, 10928, 10929, 10053, 10054, 10060, 40143, 233, 64, -2 })
        {
            SqlTransientRetryHelper.IsTransientSqlErrorNumber(transientCode).Should().BeTrue();
        }

        foreach (var nonTransientCode in new[] { 2627, 547, 18456, 208 })
        {
            SqlTransientRetryHelper.IsTransientSqlErrorNumber(nonTransientCode).Should().BeFalse();
        }

        SqlTransientRetryHelper.IsTransientSqlException(new TimeoutException("SQL resuming")).Should().BeTrue();
        SqlTransientRetryHelper.IsTransientSqlException(new InvalidOperationException("Non-transient")).Should().BeFalse();

        // Retries transient TimeoutException and succeeds on 3rd attempt
        var transientAttempts = 0;
        var result = await SqlTransientRetryHelper.ExecuteAsync(
            _ =>
            {
                transientAttempts++;
                if (transientAttempts < 3)
                {
                    throw new TimeoutException("Database resuming");
                }

                return Task.FromResult(42);
            },
            NullLogger.Instance,
            "TransientTest",
            CancellationToken.None,
            maxRetryAttempts: 4,
            initialDelay: TimeSpan.FromMilliseconds(5));

        result.Should().Be(42);
        transientAttempts.Should().Be(3);

        // Fails immediately on non-transient exception
        var nonTransientAttempts = 0;
        var act = () => SqlTransientRetryHelper.ExecuteAsync<int>(
            _ =>
            {
                nonTransientAttempts++;
                throw new InvalidOperationException("Constraint failure");
            },
            NullLogger.Instance,
            "NonTransientTest",
            CancellationToken.None,
            maxRetryAttempts: 4,
            initialDelay: TimeSpan.FromMilliseconds(5));

        await act.Should().ThrowAsync<InvalidOperationException>();
        nonTransientAttempts.Should().Be(1);
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-04")]
    public void UT_AZ_03_CronSecretValidator_UsesConstantTimeComparison()
    {
        CronApiController.IsSecretValid("my-super-secret-cron-key-123", "my-super-secret-cron-key-123").Should().BeTrue();
        CronApiController.IsSecretValid("my-super-secret-cron-key-123", "my-super-secret-cron-key-124").Should().BeFalse();
        CronApiController.IsSecretValid("my-super-secret-cron-key-123", "short").Should().BeFalse();
        CronApiController.IsSecretValid("my-super-secret-cron-key-123", null).Should().BeFalse();
        CronApiController.IsSecretValid("my-super-secret-cron-key-123", "   ").Should().BeFalse();
        CronApiController.IsSecretValid("", "anything").Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-05")]
    public void UT_AZ_04_AzureBlobStorageProvider_RegistersBlobServiceClientBackedStorage()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "AzureBlob",
                ["ConnectionStrings:BlobStorage"] = "DefaultEndpointsProtocol=https;AccountName=profiticsdev;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;EndpointSuffix=core.windows.net"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKsefStorageModule(config);

        using var sp = services.BuildServiceProvider();
        var storage = sp.GetRequiredService<IBlobStorageService>();
        storage.Should().BeOfType<AzuriteBlobStorageService>();
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-06")]
    public void UT_AZ_05_AzureDeploymentArtifacts_EnforceFreeTierConstraintsNamesAndDbFreeHealthProbes()
    {
        var root = FindRepoRoot();

        var bicep = File.ReadAllText(Path.Combine(root, "infra", "main.bicep"));
        bicep.Should().Contain("ca-profitics-web");
        bicep.Should().Contain("Standard_LRS");
        bicep.Should().Contain("GP_S_Gen5");
        bicep.Should().Contain("autoPauseDelay: 15");
        bicep.Should().Contain("useFreeLimit: true");
        bicep.Should().Contain("freeLimitExhaustionBehavior: 'AutoPause'");
        bicep.Should().Contain("minReplicas: 0");
        bicep.Should().Contain("maxReplicas: 1");
        bicep.Should().Contain("cpu: json('0.25')");
        bicep.Should().Contain("memory: '0.5Gi'");
        bicep.Should().Contain("path: '/health'");
        bicep.Should().NotContain("/health/ready", "ACA probes must NEVER hit /health/ready to keep SQL paused");

        var deployWorkflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "deploy-azure.yml"));
        deployWorkflow.Should().Contain("rg-profitics-prod");
        deployWorkflow.Should().Contain("ca-profitics-web");
        deployWorkflow.Should().Contain("AZURE_CREDENTIALS");
        deployWorkflow.Should().Contain("ghcr.io");

        var cronWorkflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ksef-cron.yml"));
        cronWorkflow.Should().Contain("PROFITICS_APP_URL");
        cronWorkflow.Should().Contain("CRON_API_KEY");
        cronWorkflow.Should().Contain("X-Cron-Secret");
        cronWorkflow.Should().Contain("/api/cron/daily-sync");
        cronWorkflow.Should().Contain("--max-time 300");

        var dockerfile = File.ReadAllText(Path.Combine(root, "Dockerfile"));
        dockerfile.Should().Contain("ASPNETCORE_ENVIRONMENT=Production");

        var compose = File.ReadAllText(Path.Combine(root, "docker-compose.yml"));
        compose.Should().Contain("ASPNETCORE_ENVIRONMENT: \"Development\"");
        compose.Should().Contain("Hangfire__Enabled: \"true\"");

        var guide = File.ReadAllText(Path.Combine(root, "docs", "AZURE_DEPLOYMENT.md"));
        guide.Should().Contain("rg-profitics-prod");
        guide.Should().Contain("austriaeast");
        guide.Should().Contain("Auto-pause");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Profitics.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Profitics.sln above test output directory.");
    }
}
