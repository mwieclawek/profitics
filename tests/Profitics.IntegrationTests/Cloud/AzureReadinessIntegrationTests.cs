using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Persistence;
using Profitics.IntegrationTests.Infrastructure;
using Profitics.Web;
using Profitics.Web.Api;
using Xunit;

namespace Profitics.IntegrationTests.Cloud;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class AzureReadinessIntegrationTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly MsSqlContainerFixture _fixture;

    public AzureReadinessIntegrationTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    [Trait("Requirement", "REQ-AZURE-01")]
    public async Task IT_AZ_01_HangfireAndSwaggerDisabled_OmitsServicesReturns404AndHidesNavbarLinks()
    {
        await using var disabledFactory = new ProfiticsWebFactory(_fixture.ConnectionString);
        using var cloudStyleFactory = disabledFactory.WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Hangfire:Enabled"] = "false",
                    ["Swagger:Enabled"] = "false"
                });
            }));

        cloudStyleFactory.Services.GetService<IRecurringJobManager>().Should().BeNull();
        cloudStyleFactory.Services.GetService<IBackgroundJobClient>().Should().BeNull();

        using var authClient = await CreateAuthenticatedClientAsync(cloudStyleFactory);
        (await authClient.GetAsync("/hangfire")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await authClient.GetAsync("/swagger/v1/swagger.json")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var dashboardResp = await authClient.GetAsync("/");
        dashboardResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await dashboardResp.Content.ReadAsStringAsync();
        html.Should().NotContain("href=\"/hangfire\"");
        html.Should().NotContain("href=\"/swagger\"");

        // When enabled explicitly, navbar shows Swagger API link
        using var swaggerEnabledFactory = disabledFactory.WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Hangfire:Enabled"] = "false",
                    ["Swagger:Enabled"] = "true"
                });
            }));
        using var swaggerClient = await CreateAuthenticatedClientAsync(swaggerEnabledFactory);
        var swaggerDashHtml = await (await swaggerClient.GetAsync("/")).Content.ReadAsStringAsync();
        swaggerDashHtml.Should().Contain("href=\"/swagger\"");
        swaggerDashHtml.Should().NotContain("href=\"/hangfire\"");
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-02")]
    public async Task IT_AZ_02_DataProtection_DatabaseStorage_PersistsKeysToSqlAndDecryptsAcrossHostRestarts()
    {
        const string plaintextToken = "ksef-prod-secret-token-az-003";
        string encryptedPayload;

        var tempEmptyDir1 = Path.Combine(Path.GetTempPath(), $"dp-empty-1-{Guid.NewGuid():N}");
        var tempEmptyDir2 = Path.Combine(Path.GetTempPath(), $"dp-empty-2-{Guid.NewGuid():N}");

        try
        {
            await using (var host1 = new ProfiticsWebFactory(_fixture.ConnectionString))
            using (var dbHost1 = host1.WithWebHostBuilder(b =>
                b.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["DataProtection:Storage"] = "Database",
                        ["DataProtection:KeyRingPath"] = tempEmptyDir1
                    });
                })))
            {
                var protector1 = dbHost1.Services.GetRequiredService<ISecretProtector>();
                encryptedPayload = protector1.Protect(plaintextToken);
            }

            await using (var db = _fixture.CreateDbContext())
            {
                (await db.DataProtectionKeys.CountAsync()).Should().BeGreaterThan(0);
            }

            // Fresh host #2 with no shared filesystem must decrypt using dbo.DataProtectionKeys
            await using (var host2 = new ProfiticsWebFactory(_fixture.ConnectionString))
            using (var dbHost2 = host2.WithWebHostBuilder(b =>
                b.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["DataProtection:Storage"] = "Database",
                        ["DataProtection:KeyRingPath"] = tempEmptyDir2
                    });
                })))
            {
                var protector2 = dbHost2.Services.GetRequiredService<ISecretProtector>();
                protector2.Unprotect(encryptedPayload).Should().Be(plaintextToken);
            }
        }
        finally
        {
            if (Directory.Exists(tempEmptyDir1)) Directory.Delete(tempEmptyDir1, true);
            if (Directory.Exists(tempEmptyDir2)) Directory.Delete(tempEmptyDir2, true);
        }
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-03")]
    public async Task IT_AZ_03_EfCoreExecutionStrategy_IsEnabledAndDapperQueriesExecuteCleanly()
    {
        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var strategy = db.Database.CreateExecutionStrategy();
        strategy.RetriesOnFailure.Should().BeTrue();

        var analytics = scope.ServiceProvider.GetRequiredService<IAnalyticsReadRepository>();
        var summary = await analytics.GetCostSummaryByCategoryAsync(
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31));
        summary.Should().NotBeNull();
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-04")]
    public async Task IT_AZ_04_CronDailySyncEndpoint_EnforcesSecretSingleFlightLockAndSyncExecution()
    {
        const string cronSecret = "test-cron-api-key-super-secure";
        var nowUtc = new DateTimeOffset(2026, 12, 15, 7, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);

        // 1. Empty Cron:ApiKey -> 503 Service Unavailable
        await using (var noKeyBase = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime))
        using (var noKeyClient = noKeyBase.CreateUnauthenticatedClient())
        {
            var resp503 = await noKeyClient.PostAsync("/api/cron/daily-sync", null);
            resp503.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        }

        const string ksefNr = "9990000014-20261215-CRON0001-01";
        var xml = TestDataFactory.BuildKsefFa2Xml(
            "FV/CRON/1",
            "9990000014",
            "GastroHurt - DEMO",
            new DateOnly(2026, 12, 10),
            new DateOnly(2026, 12, 20),
            [new("Masło", "kg", 2m, 30m)],
            ksefNumber: ksefNr);

        var stubClient = new CronStubKsefClient(
            [new KsefInvoiceMetadataDto(ksefNr, nowUtc.AddMinutes(-10).UtcDateTime)],
            new Dictionary<string, byte[]> { [ksefNr] = xml });

        await using var baseFactory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var configuredFactory = baseFactory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Cron:ApiKey"] = cronSecret
                });
            });
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IKsefClient>();
                s.AddScoped<IKsefClient>(_ => stubClient);
            });
        });

        using var client = configuredFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        // 2. Missing or wrong X-Cron-Secret -> 401 Unauthorized
        (await client.PostAsync("/api/cron/daily-sync", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using (var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/cron/daily-sync"))
        {
            badReq.Headers.Add(CronApiController.SecretHeaderName, "wrong-secret");
            (await client.SendAsync(badReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // Seed 1 unpaid invoice (due 2026-12-10) when today was 2026-12-05
        var overdueSeedXml = TestDataFactory.BuildKsefFa2Xml(
            "FV/OVERDUE/CRON",
            "9990000014",
            "GastroHurt - DEMO",
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 10),
            [new("Ser", "kg", 1m, 100m)],
            ksefNumber: null);

        await using (var seedSp = _fixture.BuildServiceProvider(
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero))))
        await using (var seedScope = seedSp.CreateAsyncScope())
        {
            var upload = seedScope.ServiceProvider.GetRequiredService<
                Profitics.Application.Common.Messaging.ICommandHandler<
                    Profitics.Application.Common.Requests.UploadInvoiceXmlCommand,
                    ImportInvoiceResultDto>>();
            var seedRes = await upload.HandleAsync(
                new Profitics.Application.Common.Requests.UploadInvoiceXmlCommand(
                    "overdue-seed.xml",
                    overdueSeedXml,
                    ExplicitKsefNumber: null,
                    IngestionSource: IngestionSource.ManualUpload));
            seedRes.IsSuccess.Should().BeTrue();
        }

        // 3. KSeF unconfigured -> skips KSeF gracefully, transitions overdue invoice -> 200 OK
        using (var skipReq = new HttpRequestMessage(HttpMethod.Post, "/api/cron/daily-sync"))
        {
            skipReq.Headers.Add(CronApiController.SecretHeaderName, cronSecret);
            var skipResp = await client.SendAsync(skipReq);
            skipResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var skipDto = await skipResp.Content.ReadFromJsonAsync<CronDailySyncResultDto>(JsonOptions);
            skipDto.Should().NotBeNull();
            skipDto!.KsefSkipped.Should().BeTrue();
            skipDto.KsefSkipReason.Should().Be("KsefNotConfigured");
            skipDto.OverdueTransitionedCount.Should().Be(1);
        }

        // 4. Active sync in DB -> 409 Conflict
        Guid blockingRunId;
        await using (var db = _fixture.CreateDbContext())
        {
            var blocking = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, nowUtc.AddDays(-30).UtcDateTime, nowUtc.UtcDateTime, 1, nowUtc.UtcDateTime);
            blocking.MarkRunning(nowUtc.UtcDateTime);
            blockingRunId = blocking.Id;
            await db.KsefSyncLogs.AddAsync(blocking);
            await db.SaveChangesAsync();
        }

        using (var conflictReq = new HttpRequestMessage(HttpMethod.Post, "/api/cron/daily-sync"))
        {
            conflictReq.Headers.Add(CronApiController.SecretHeaderName, cronSecret);
            (await client.SendAsync(conflictReq)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        // Clear blocking run and configure connected KSeF
        await using (var db = _fixture.CreateDbContext())
        {
            var row = await db.KsefSyncLogs.SingleAsync(x => x.Id == blockingRunId);
            row.MarkCancelled(nowUtc.UtcDateTime, "Test cleanup");

            var cfg = KsefConfiguration.Create(
                "9990000089",
                KsefEnvironment.Test,
                KsefAuthMode.Token,
                "enc-token",
                "1234",
                null,
                null,
                autoSyncEnabled: false,
                syncIntervalMinutes: 15,
                nowUtc.UtcDateTime).Value;
            cfg.MarkConnected(nowUtc.UtcDateTime);
            await db.KsefConfigurations.AddAsync(cfg);
            await db.SaveChangesAsync();
        }

        // 5. Configured KSeF -> executes synchronously and imports invoice -> 200 OK
        using (var syncReq = new HttpRequestMessage(HttpMethod.Post, "/api/cron/daily-sync"))
        {
            syncReq.Headers.Add(CronApiController.SecretHeaderName, cronSecret);
            var syncResp = await client.SendAsync(syncReq);
            syncResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var dto = await syncResp.Content.ReadFromJsonAsync<CronDailySyncResultDto>(JsonOptions);
            dto.Should().NotBeNull();
            dto!.KsefExecuted.Should().BeTrue();
            dto.KsefSkipped.Should().BeFalse();
            dto.KsefStatus.Should().Be(SyncStatus.Succeeded);
            dto.KsefFetchedCount.Should().Be(1);
            dto.KsefImportedCount.Should().Be(1);
            dto.OverdueTransitionedCount.Should().Be(0);
        }
    }

    [Fact]
    [Trait("Requirement", "REQ-AZURE-05")]
    public async Task IT_AZ_05_HealthLivenessIsDatabaseFreeWhileReadinessChecksSqlAndForwardedHeadersWork()
    {
        const string unreachableSql = "Server=127.0.0.1,59999;Database=NonExistentDb;User Id=sa;Password=Wrong!123;TrustServerCertificate=True;Connect Timeout=1";
        await using var baseFactory = new ProfiticsWebFactory(unreachableSql);
        using var cloudFactory = baseFactory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = unreachableSql,
                    ["Database:AutoMigrateOnStartup"] = "false",
                    ["Database:SeedOnStartup"] = "false",
                    ["DataProtection:Storage"] = "FileSystem",
                    ["ForwardedHeaders:Enabled"] = "true"
                });
            });
        });

        using var client = cloudFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        // /health must succeed fast without connecting to SQL Server
        using var healthReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        healthReq.Headers.Add("X-Forwarded-Proto", "https");
        healthReq.Headers.Add("X-Forwarded-Host", "ca-profitics-web.austriaeast.azurecontainerapps.io");

        var healthResp = await client.SendAsync(healthReq);
        healthResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await healthResp.Content.ReadAsStringAsync()).Should().Be("Healthy");

        // /health/ready hits SQL Server and fails when SQL is unreachable
        var readyResp = await client.GetAsync("/health/ready");
        readyResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        // X-Forwarded-Proto: https + X-Forwarded-Host honored in auth redirect
        using var dashReq = new HttpRequestMessage(HttpMethod.Get, "/");
        dashReq.Headers.Add("X-Forwarded-Proto", "https");
        dashReq.Headers.Add("X-Forwarded-Host", "ca-profitics-web.austriaeast.azurecontainerapps.io");

        var dashResp = await client.SendAsync(dashReq);
        dashResp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        dashResp.Headers.Location?.ToString().Should().StartWith("https://ca-profitics-web.austriaeast.azurecontainerapps.io/");
    }

    private static async Task<HttpClient> CreateAuthenticatedClientAsync(WebApplicationFactory<Program> customFactory)
    {
        await using (var scope = customFactory.Services.CreateAsyncScope())
        {
            var seeder = scope.ServiceProvider.GetRequiredService<Profitics.Infrastructure.Seeding.SystemBaselineSeeder>();
            await seeder.SeedAsync();
        }

        var client = customFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var loginPost = await SubmitLoginFormAsync(client, ProfiticsWebFactory.DefaultAdminPassword);
        if (loginPost.StatusCode == HttpStatusCode.OK)
        {
            loginPost = await SubmitLoginFormAsync(client, "TestStrongPassword123!");
        }

        loginPost.StatusCode.Should().Be(HttpStatusCode.Redirect);

        if (loginPost.Headers.Location?.OriginalString.Contains("/Account/ChangePassword", StringComparison.OrdinalIgnoreCase) == true)
        {
            var cpGet = await client.GetAsync("/Account/ChangePassword");
            cpGet.EnsureSuccessStatusCode();
            var cpToken = ProfiticsWebFactory.ExtractRequestVerificationToken(await cpGet.Content.ReadAsStringAsync());

            using var cpForm = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("CurrentPassword", ProfiticsWebFactory.DefaultAdminPassword),
                new KeyValuePair<string, string>("NewPassword", "TestStrongPassword123!"),
                new KeyValuePair<string, string>("ConfirmPassword", "TestStrongPassword123!"),
                new KeyValuePair<string, string>("__RequestVerificationToken", cpToken)
            ]);
            var cpPost = await client.PostAsync("/Account/ChangePassword", cpForm);
            cpPost.StatusCode.Should().Be(HttpStatusCode.Redirect);
        }

        return client;
    }

    private static async Task<HttpResponseMessage> SubmitLoginFormAsync(HttpClient client, string password)
    {
        var loginGet = await client.GetAsync("/Account/Login");
        loginGet.EnsureSuccessStatusCode();
        var loginToken = ProfiticsWebFactory.ExtractRequestVerificationToken(await loginGet.Content.ReadAsStringAsync());

        using var loginForm = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("Email", Profitics.Infrastructure.Seeding.SystemBaselineSeeder.DefaultAdminEmail),
            new KeyValuePair<string, string>("Password", password),
            new KeyValuePair<string, string>("__RequestVerificationToken", loginToken)
        ]);
        return await client.PostAsync("/Account/Login", loginForm);
    }

    private sealed class CronStubKsefClient : IKsefClient
    {
        private readonly IReadOnlyList<KsefInvoiceMetadataDto> _metadata;
        private readonly Dictionary<string, byte[]> _xmls;

        public CronStubKsefClient(IReadOnlyList<KsefInvoiceMetadataDto> metadata, Dictionary<string, byte[]> xmls)
        {
            _metadata = metadata;
            _xmls = xmls;
        }

        public Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>> QueryInvoiceMetadataAsync(
            DateTime sinceUtc,
            DateTime untilUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(_metadata));

        public Task<Result<byte[]>> DownloadInvoiceXmlAsync(string ksefNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult(_xmls.TryGetValue(ksefNumber, out var bytes)
                ? Result.Success(bytes)
                : Result.Failure<byte[]>(Profitics.Application.Common.Errors.DomainErrors.KsefApi.SyncFailed("Missing XML")));

        public Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
            DateTime sinceUtc,
            DateTime untilUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(
                _metadata.Select(m => new KsefFetchedInvoiceDto(m.KsefNumber, m.InvoicingTimestampUtc, _xmls[m.KsefNumber])).ToList()));
    }
}
