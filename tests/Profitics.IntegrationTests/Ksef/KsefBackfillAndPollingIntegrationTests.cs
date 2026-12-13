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

        var allItems = new[]
        {
            new KsefInvoiceMetadataDto(existingKsef, new DateTime(2026, 11, 15, 11, 40, 0, DateTimeKind.Utc)),
            new KsefInvoiceMetadataDto(newKsef, newAcceptedTs)
        };

        var stubClient = new StubKsefClient((since, until, _) =>
        {
            var matched = allItems.Where(i => i.InvoicingTimestampUtc >= since && i.InvoicingTimestampUtc <= until).ToList();
            var xmls = matched.Any(m => m.KsefNumber == newKsef)
                ? new Dictionary<string, byte[]> { [newKsef] = newXml }
                : new Dictionary<string, byte[]>();
            return Task.FromResult((Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(matched), xmls));
        });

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

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-01")]
    public async Task IT_KSEF_FIX_01_ParallelXmlDownloadViaDynamicKsefClient_SharingRealScopedDbContext_Succeeds()
    {
        var nowUtc = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);

        var xmls = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["9990000014-20261201-FIX00001-01"] = TestDataFactory.BuildKsefFa2Xml("FV/FIX/1", "9990000014", "Dostawca A", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), [new("Pomidory", "kg", 2m, 10m)], ksefNumber: "9990000014-20261201-FIX00001-01"),
            ["9990000014-20261202-FIX00002-01"] = TestDataFactory.BuildKsefFa2Xml("FV/FIX/2", "9990000014", "Dostawca A", new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 16), [new("Oliwa", "l", 1m, 40m)], ksefNumber: "9990000014-20261202-FIX00002-01"),
            ["9990000014-20261203-FIX00003-01"] = TestDataFactory.BuildKsefFa2Xml("FV/FIX/3", "9990000014", "Dostawca A", new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 17), [new("Mąka", "kg", 5m, 6m)], ksefNumber: "9990000014-20261203-FIX00003-01"),
            ["9990000014-20261204-FIX00004-01"] = TestDataFactory.BuildKsefFa2Xml("FV/FIX/4", "9990000014", "Dostawca A", new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 18), [new("Ser", "kg", 3m, 25m)], ksefNumber: "9990000014-20261204-FIX00004-01")
        };

        var httpHandler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonHttpResponse(HttpStatusCode.OK, new { challenge = "CH-IT-FIX" }));
            }

            if (path.EndsWith("/auth/ksef-token", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonHttpResponse(HttpStatusCode.Accepted, new
                {
                    authenticationToken = new { token = "auth-it", validUntil = nowUtc.AddMinutes(5).UtcDateTime },
                    referenceNumber = "REF-IT"
                }));
            }

            if (path.EndsWith("/auth/token/redeem", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonHttpResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "jwt-it", validUntil = nowUtc.AddMinutes(15).UtcDateTime },
                    refreshToken = new { token = "ref-it", validUntil = nowUtc.AddHours(1).UtcDateTime }
                }));
            }

            if (path.Contains("/invoices/query/metadata", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonHttpResponse(HttpStatusCode.OK, new
                {
                    hasMore = false,
                    isTruncated = false,
                    invoices = xmls.Keys.Select((k, idx) => new
                    {
                        ksefNumber = k,
                        permanentStorageDate = nowUtc.AddMinutes(-30 + idx).UtcDateTime
                    }).ToArray()
                }));
            }

            if (path.Contains("/invoices/ksef/", StringComparison.Ordinal))
            {
                var ksefNo = Uri.UnescapeDataString(path.Split("/invoices/ksef/", StringSplitOptions.None)[1]);
                if (xmls.TryGetValue(ksefNo, out var bytes))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bytes)
                    });
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.AddHttpClient(Profitics.Infrastructure.Ksef.KsefAuthTokenProvider.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => httpHandler);
                s.AddHttpClient<Profitics.Infrastructure.Ksef.KsefHttpClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => httpHandler);
            }));

        using var client = await CreateConfiguredAuthenticatedClientAsync(customFactory, nowUtc.UtcDateTime);

        var triggerResp = await client.PostAsync("/api/ksef/sync/incremental", null);
        triggerResp.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var finalStatus = await WaitUntilSyncFinishesAsync(client);
        finalStatus.Status.Should().Be(SyncStatus.Succeeded, $"Error was: {finalStatus.ErrorMessage}");
        finalStatus.FetchedCount.Should().Be(4);
        finalStatus.ImportedCount.Should().Be(4);
        finalStatus.FailedCount.Should().Be(0);

        await using var db = _fixture.CreateDbContext();
        (await db.Invoices.CountAsync()).Should().Be(4);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-04")]
    public async Task IT_KSEF_FIX_02_CancelEndpoint_MarksStuckDbRunCancelledAndUnblocksSubsequentSync()
    {
        var nowUtc = new DateTimeOffset(2026, 12, 9, 1, 30, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);
        var stubClient = new StubKsefClient((_, _, _) => Task.FromResult((
            Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()),
            new Dictionary<string, byte[]>())));

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IKsefClient>();
                s.AddScoped<IKsefClient>(_ => stubClient);
            }));

        using var client = await CreateConfiguredAuthenticatedClientAsync(customFactory, nowUtc.UtcDateTime);

        // Seed stuck Running job in SQL Server DB
        Guid stuckRunId;
        await using (var db = _fixture.CreateDbContext())
        {
            var stuck = KsefSyncLog.CreateQueued(
                KsefSyncMode.Incremental,
                nowUtc.UtcDateTime.AddDays(-30),
                nowUtc.UtcDateTime,
                1,
                nowUtc.UtcDateTime.AddMinutes(-2));
            stuck.MarkRunning(nowUtc.UtcDateTime.AddMinutes(-1));
            stuck.BeginChunk(nowUtc.UtcDateTime.AddDays(-30), nowUtc.UtcDateTime, nowUtc.UtcDateTime.AddMinutes(-1));
            stuckRunId = stuck.Id;
            await db.KsefSyncLogs.AddAsync(stuck);
            await db.SaveChangesAsync();
        }

        var stuckStatus = await client.GetFromJsonAsync<KsefSyncStatusDto>("/api/ksef/sync/status", JsonOptions);
        stuckStatus.Should().NotBeNull();
        stuckStatus!.IsRunning.Should().BeTrue();
        stuckStatus.ActiveRunId.Should().Be(stuckRunId);

        var cancelResp = await client.PostAsync("/api/ksef/sync/cancel", null);
        cancelResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterCancel = await cancelResp.Content.ReadFromJsonAsync<KsefSyncStatusDto>(JsonOptions);
        afterCancel.Should().NotBeNull();
        afterCancel!.IsRunning.Should().BeFalse();

        await using (var verifyDb = _fixture.CreateDbContext())
        {
            var dbLog = await verifyDb.KsefSyncLogs.SingleAsync(x => x.Id == stuckRunId);
            dbLog.Status.Should().Be(SyncStatus.Cancelled);
        }

        // Next sync request is unblocked
        fakeTime.Advance(TimeSpan.FromSeconds(5));
        var nextResp = await client.PostAsync("/api/ksef/sync/incremental", null);
        nextResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
        KsefSyncStatusDto? final = null;
        for (var i = 0; i < 100; i++)
        {
            var candidate = await client.GetFromJsonAsync<KsefSyncStatusDto>("/api/ksef/sync/status", JsonOptions);
            if (candidate is { IsRunning: false, LastCompletedRun: not null } && candidate.LastCompletedRun.Id != stuckRunId)
            {
                final = candidate;
                break;
            }

            await Task.Delay(100);
        }

        final.Should().NotBeNull();
        final!.Status.Should().Be(SyncStatus.Succeeded);
        final.LastCompletedRun!.Id.Should().NotBe(stuckRunId);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-05")]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-04")]
    public async Task IT_KSEF_FIX_03_UploadsPageHasSingleCoordinatorPathAndSyncKsefFormUsesCoordinator()
    {
        var nowUtc = new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(nowUtc);
        var stubClient = new StubKsefClient((_, _, _) => Task.FromResult((
            Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()),
            new Dictionary<string, byte[]>())));

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, fakeTime);
        using var customFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IKsefClient>();
                s.AddScoped<IKsefClient>(_ => stubClient);
            }));

        using var client = await CreateConfiguredAuthenticatedClientAsync(customFactory, nowUtc.UtcDateTime);

        var uploadsGet = await client.GetAsync("/Uploads");
        uploadsGet.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await uploadsGet.Content.ReadAsStringAsync();

        html.Should().NotContain("Synchronizuj z KSeF");
        html.Should().NotContain("/Uploads/SyncKsef");
        html.Should().Contain("Sprawdź nowe teraz");
        html.Should().Contain("Anuluj / Resetuj");

        // Backward-compatibility check: even direct POST /Uploads/SyncKsef uses KsefSyncCoordinator (RequestedFromUtc != null)
        var token = ProfiticsWebFactory.ExtractRequestVerificationToken(html);
        using var syncForm = new FormUrlEncodedContent([new KeyValuePair<string, string>("__RequestVerificationToken", token)]);
        var postResp = await client.PostAsync("/Uploads/SyncKsef", syncForm);
        postResp.StatusCode.Should().Be(HttpStatusCode.Redirect);

        var finalStatus = await WaitUntilSyncFinishesAsync(client);
        finalStatus.Status.Should().Be(SyncStatus.Succeeded);

        await using var db = _fixture.CreateDbContext();
        var log = await db.KsefSyncLogs.SingleAsync();
        log.RequestedFromUtc.Should().NotBeNull();
        log.RequestedToUtc.Should().NotBeNull();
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

    private static HttpResponseMessage JsonHttpResponse(HttpStatusCode statusCode, object payload) =>
        new(statusCode)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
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
