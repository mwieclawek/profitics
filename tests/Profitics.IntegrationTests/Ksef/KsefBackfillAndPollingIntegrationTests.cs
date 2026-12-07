using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.IntegrationTests.Infrastructure;
using Xunit;

namespace Profitics.IntegrationTests.Ksef;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class KsefBackfillAndPollingIntegrationTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly MsSqlContainerFixture _fixture;

    public KsefBackfillAndPollingIntegrationTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-01")]
    [Trait("Requirement", "REQ-KSEF-SYNC-02")]
    [Trait("Requirement", "REQ-KSEF-SYNC-03")]
    [Trait("Requirement", "REQ-KSEF-SYNC-10")]
    public async Task IT_SYNC_01_BackfillApi_EnqueuesChunksCheckpointsAndUpdatesStatusAndLogs()
    {
        var nowUtc = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);
        var stubClient = new StubKsefClient((since, until, _) =>
        {
            if (since.Month == 9)
            {
                const string nr = "9990000014-20260915-BACKFILL01-01";
                var xml = TestDataFactory.BuildKsefFa2Xml(
                    "FV/BF/01", "9990000014", "GastroHurt - DEMO",
                    new DateOnly(2026, 9, 15), new DateOnly(2026, 9, 30),
                    [new TestDataFactory.TestInvoiceLineInput("Oliwa", "l", 2m, 35m)],
                    ksefNumber: nr);
                return Task.FromResult(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>([new(nr, since.AddDays(1))]))
                    .ContinueWith(t => (t.Result, new Dictionary<string, byte[]> { [nr] = xml }));
            }

            return Task.FromResult((
                Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()),
                new Dictionary<string, byte[]>()));
        });

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IKsefClient>();
                s.AddScoped<IKsefClient>(_ => stubClient);
            }));

        using var client = await CreateConfiguredAuthenticatedClientAsync(customFactory, nowUtc.UtcDateTime);

        var backfillResponse = await client.PostAsJsonAsync(
            "/api/ksef/sync/backfill",
            new { fromDate = "2026-09-10", toDate = "2026-11-15" });

        backfillResponse.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var finalStatus = await WaitUntilSyncFinishesAsync(client);
        finalStatus.IsRunning.Should().BeFalse();
        finalStatus.Status.Should().Be(SyncStatus.Succeeded);
        finalStatus.Mode.Should().Be(KsefSyncMode.Backfill);
        finalStatus.TotalChunks.Should().Be(3); // 66+ days = 3 chunks
        finalStatus.CompletedChunks.Should().Be(3);
        finalStatus.ImportedCount.Should().Be(1);

        var logsResponse = await client.GetAsync("/api/ksef/sync/logs?take=10");
        logsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var logs = await logsResponse.Content.ReadFromJsonAsync<List<KsefSyncLogDto>>(JsonOptions);
        logs.Should().NotBeNull();
        logs!.Should().ContainSingle(l => l.Mode == KsefSyncMode.Backfill && l.CompletedChunks == 3 && l.ImportedCount == 1);

        await using var db = _fixture.CreateDbContext();
        (await db.Invoices.CountAsync()).Should().Be(1);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-04")]
    [Trait("Requirement", "REQ-KSEF-SYNC-05")]
    public async Task IT_SYNC_02_IncrementalPolling_UsesBatchDedupAndAdvancesKsefCursor()
    {
        var nowUtc = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);

        const string existingKsef = "9990000014-20261110-EXISTING-01";
        const string newKsef = "9990000014-20261115-NEWONE01-01";
        var newAcceptedTs = new DateTime(2026, 11, 15, 11, 50, 0, DateTimeKind.Utc);

        var existingXml = TestDataFactory.BuildKsefFa2Xml(
            "FV/EX/1", "9990000014", "GastroHurt - DEMO",
            new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 24),
            [new TestDataFactory.TestInvoiceLineInput("Masło", "kg", 1m, 30m)],
            ksefNumber: existingKsef);

        var newXml = TestDataFactory.BuildKsefFa2Xml(
            "FV/NEW/1", "9990000014", "GastroHurt - DEMO",
            new DateOnly(2026, 10, 20), new DateOnly(2026, 11, 28), // older IssueDate, recent KSeF acceptance
            [new TestDataFactory.TestInvoiceLineInput("Kawa", "kg", 2m, 65m)],
            ksefNumber: newKsef);

        // Seed existing invoice before incremental poll
        await using (var sp = _fixture.BuildServiceProvider(fakeTime))
        await using (var scope = sp.CreateAsyncScope())
        {
            var upload = scope.ServiceProvider.GetRequiredService<Profitics.Application.Common.Messaging.ICommandHandler<Profitics.Application.Common.Requests.UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
            var res = await upload.HandleAsync(new Profitics.Application.Common.Requests.UploadInvoiceXmlCommand("ex.xml", existingXml, existingKsef));
            res.IsSuccess.Should().BeTrue();
        }

        var stubClient = new StubKsefClient((_, _, _) => Task.FromResult((
            Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(
            [
                new KsefInvoiceMetadataDto(existingKsef, new DateTime(2026, 11, 15, 11, 40, 0, DateTimeKind.Utc)),
                new KsefInvoiceMetadataDto(newKsef, newAcceptedTs)
            ]),
            new Dictionary<string, byte[]> { [newKsef] = newXml })));

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IKsefClient>();
                s.AddScoped<IKsefClient>(_ => stubClient);
            }));

        using var client = await CreateConfiguredAuthenticatedClientAsync(customFactory, nowUtc.UtcDateTime);

        var resp = await client.PostAsync("/api/ksef/sync/incremental", null);
        resp.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var status = await WaitUntilSyncFinishesAsync(client);
        status.Status.Should().Be(SyncStatus.Succeeded);
        status.FetchedCount.Should().Be(2);
        status.SkippedDuplicateCount.Should().Be(1);
        status.ImportedCount.Should().Be(1);

        stubClient.DownloadedKsefNumbers.Should().Equal(newKsef);

        await using var db = _fixture.CreateDbContext();
        var cfg = await db.KsefConfigurations.SingleAsync();
        cfg.LastSyncedKsefTimestampUtc.Should().Be(newAcceptedTs);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-07")]
    public async Task IT_SYNC_03_ConcurrentSyncTrigger_Returns409Conflict()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nowUtc = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);

        var blockingClient = new StubKsefClient(async (_, _, ct) =>
        {
            started.TrySetResult();
            await gate.Task.WaitAsync(ct);
            return (Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()), new Dictionary<string, byte[]>());
        });

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IKsefClient>();
                s.AddScoped<IKsefClient>(_ => blockingClient);
            }));

        using var client = await CreateConfiguredAuthenticatedClientAsync(customFactory, nowUtc.UtcDateTime);

        var first = await client.PostAsync("/api/ksef/sync/incremental", null);
        first.StatusCode.Should().Be(HttpStatusCode.Accepted);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var duplicateInc = await client.PostAsync("/api/ksef/sync/incremental", null);
        duplicateInc.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicateInc.Content.ReadAsStringAsync()).Should().Contain("KsefApi.SyncAlreadyRunning");

        var duplicateBackfill = await client.PostAsJsonAsync("/api/ksef/sync/backfill", new { preset = "1m" });
        duplicateBackfill.StatusCode.Should().Be(HttpStatusCode.Conflict);

        gate.TrySetResult();
        await WaitUntilSyncFinishesAsync(client);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-05")]
    public async Task IT_SYNC_04_GetExistingKsefNumbersAsync_BatchLookupOver500Items_WorksAgainstSqlServer()
    {
        await using var sp = _fixture.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Profitics.Infrastructure.Persistence.AppDbContext>();
        var repo = scope.ServiceProvider.GetRequiredService<IInvoiceRepository>();
        var utc = DateTime.UtcNow;

        var invoices = new List<Invoice>(600);
        for (var i = 0; i < 600; i++)
        {
            var ksef = $"9990000014-20261001-BATCH{i:D4}-01";
            var inv = Invoice.Create(
                ksef,
                $"{i:x64}".PadLeft(64, '0'),
                $"FV/B/{i}",
                "9990000014",
                "Batch Supplier",
                null,
                new DateOnly(2026, 10, 1),
                null,
                new DateOnly(2026, 10, 15),
                false,
                "PLN",
                100m,
                23m,
                123m,
                false,
                IngestionSource.KsefApi,
                $"2026/10/{i}.xml",
                utc,
                new DateOnly(2026, 10, 15)).Value;
            invoices.Add(inv);
        }

        await db.Invoices.AddRangeAsync(invoices);
        await db.SaveChangesAsync();

        var candidates = Enumerable.Range(0, 1100)
            .Select(i => $"9990000014-20261001-BATCH{i:D4}-01")
            .ToList();

        var found = await repo.GetExistingKsefNumbersAsync(candidates);

        found.Should().HaveCount(600);
        found.Should().Contain("9990000014-20261001-BATCH0000-01");
        found.Should().Contain("9990000014-20261001-BATCH0599-01");
        found.Should().NotContain("9990000014-20261001-BATCH0600-01");
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-01")]
    [Trait("Requirement", "REQ-KSEF-SYNC-06")]
    [Trait("Requirement", "REQ-KSEF-SYNC-10")]
    public async Task IT_SYNC_05_SettingsAndUploadsViews_RenderBackfillPresetsCheckNowAndStatusHook()
    {
        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString);
        using var client = await factory.CreateAuthenticatedClientAsync();

        foreach (var route in new[] { "/Settings/Ksef", "/Uploads" })
        {
            var resp = await client.GetAsync(route);
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var html = await resp.Content.ReadAsStringAsync();
            html.Should().Contain("Pobierz historię z KSeF");
            html.Should().Contain("Sprawdź nowe teraz");
            html.Should().Contain("1 miesiąc");
            html.Should().Contain("12 miesięcy");
            html.Should().Contain("/api/ksef/sync/status");
        }
    }

    private async Task<HttpClient> CreateConfiguredAuthenticatedClientAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        DateTime utcNow)
    {
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var seeder = scope.ServiceProvider.GetRequiredService<Profitics.Infrastructure.Seeding.SystemBaselineSeeder>();
            await seeder.SeedAsync();
        }

        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var loginGet = await client.GetAsync("/Account/Login");
        loginGet.EnsureSuccessStatusCode();
        var loginToken = ProfiticsWebFactory.ExtractRequestVerificationToken(await loginGet.Content.ReadAsStringAsync());

        using var loginForm = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("Email", Profitics.Infrastructure.Seeding.SystemBaselineSeeder.DefaultAdminEmail),
            new KeyValuePair<string, string>("Password", ProfiticsWebFactory.DefaultAdminPassword),
            new KeyValuePair<string, string>("__RequestVerificationToken", loginToken)
        ]);
        var loginPost = await client.PostAsync("/Account/Login", loginForm);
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

        var putResp = await client.PutAsJsonAsync(
            "/api/settings/ksef",
            new Profitics.Web.Api.SaveKsefSettingsJsonRequest(
                CompanyNip: "9990000089",
                Environment: KsefEnvironment.Test,
                AuthMode: KsefAuthMode.Token,
                PlaintextToken: "test-ksef-token-9999",
                AutoSyncEnabled: true,
                SyncIntervalMinutes: 15));
        putResp.EnsureSuccessStatusCode();

        await using var db = _fixture.CreateDbContext();
        var cfg = await db.KsefConfigurations.SingleAsync();
        cfg.MarkConnected(utcNow);
        await db.SaveChangesAsync();

        return client;
    }

    private static async Task<KsefSyncStatusDto> WaitUntilSyncFinishesAsync(HttpClient client)
    {
        for (var i = 0; i < 100; i++)
        {
            var status = await client.GetFromJsonAsync<KsefSyncStatusDto>("/api/ksef/sync/status", JsonOptions);
            if (status is { IsRunning: false, Status: not null })
            {
                return status;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Timed out waiting for background KSeF sync run to complete.");
    }

    private sealed class StubKsefClient : IKsefClient
    {
        private readonly Func<DateTime, DateTime, CancellationToken, Task<(Result<IReadOnlyList<KsefInvoiceMetadataDto>> Metadata, Dictionary<string, byte[]> Xmls)>> _handler;
        private readonly Dictionary<string, byte[]> _xmlCache = new(StringComparer.Ordinal);
        private readonly object _lock = new();

        public List<string> DownloadedKsefNumbers { get; } = [];

        public StubKsefClient(
            Func<DateTime, DateTime, CancellationToken, Task<(Result<IReadOnlyList<KsefInvoiceMetadataDto>>, Dictionary<string, byte[]>)>> handler)
        {
            _handler = handler;
        }

        public async Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>> QueryInvoiceMetadataAsync(
            DateTime sinceUtc,
            DateTime untilUtc,
            CancellationToken cancellationToken = default)
        {
            var (metadata, xmls) = await _handler(sinceUtc, untilUtc, cancellationToken);
            lock (_lock)
            {
                foreach (var kvp in xmls)
                {
                    _xmlCache[kvp.Key] = kvp.Value;
                }
            }

            return metadata;
        }

        public Task<Result<byte[]>> DownloadInvoiceXmlAsync(string ksefNumber, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                DownloadedKsefNumbers.Add(ksefNumber);
                if (_xmlCache.TryGetValue(ksefNumber, out var bytes))
                {
                    return Task.FromResult(Result.Success(bytes));
                }
            }

            return Task.FromResult(Result.Failure<byte[]>(
                Profitics.Application.Common.Errors.DomainErrors.KsefApi.SyncFailed($"Missing XML for {ksefNumber}")));
        }

        public async Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
            DateTime sinceUtc,
            DateTime untilUtc,
            CancellationToken cancellationToken = default)
        {
            var meta = await QueryInvoiceMetadataAsync(sinceUtc, untilUtc, cancellationToken);
            if (meta.IsFailure) return meta.Error;

            var list = new List<KsefFetchedInvoiceDto>();
            foreach (var item in meta.Value)
            {
                var xml = await DownloadInvoiceXmlAsync(item.KsefNumber, cancellationToken);
                if (xml.IsFailure) return xml.Error;
                list.Add(new KsefFetchedInvoiceDto(item.KsefNumber, item.InvoicingTimestampUtc, xml.Value));
            }

            return Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(list);
        }
    }
}
