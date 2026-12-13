using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Ksef;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefSyncEngineTests
{
    private readonly IKsefClient _ksefClient = Substitute.For<IKsefClient>();
    private readonly IKsefConfigurationRepository _configRepo = Substitute.For<IKsefConfigurationRepository>();
    private readonly IKsefSyncLogRepository _syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
    private readonly IInvoiceRepository _invoiceRepo = Substitute.For<IInvoiceRepository>();
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _uploadHandler =
        Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 6, 10, 15, 0, TimeSpan.Zero));

    private KsefConfiguration CreateConfiguredKsef(DateTime? initialCursor = null)
    {
        var utc = _timeProvider.GetUtcNow().UtcDateTime;
        var cfg = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            "enc-token",
            "1234",
            null,
            null,
            autoSyncEnabled: true,
            syncIntervalMinutes: 15,
            utc).Value;
        cfg.MarkConnected(utc);
        if (initialCursor.HasValue)
        {
            cfg.AdvanceSyncCursor(initialCursor.Value, utc);
        }

        return cfg;
    }

    private KsefSyncEngine CreateSut(int maxConcurrentDownloads = 2) =>
        new(
            _ksefClient,
            _configRepo,
            _syncLogRepo,
            _invoiceRepo,
            _uploadHandler,
            _unitOfWork,
            _timeProvider,
            Options.Create(new KsefOptions { MaxConcurrentXmlDownloads = maxConcurrentDownloads, OverlapMinutes = 15 }),
            NullLogger<KsefSyncEngine>.Instance);

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-04")]
    public async Task ExecuteRunAsync_IncrementalAdvancesCursorMonotonicallyAndBackfillNeverRegressesIt()
    {
        // UT-SYNC-04
        var initialCursor = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var config = CreateConfiguredKsef(initialCursor);
        _configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var incrementalFrom = initialCursor.AddMinutes(-15); // 09:45Z
        var log = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, incrementalFrom, nowUtc, 1, nowUtc);
        _syncLogRepo.GetByIdAsync(log.Id, Arg.Any<CancellationToken>()).Returns(log);

        var acceptedTs = new DateTime(2026, 12, 6, 10, 5, 0, DateTimeKind.Utc);
        const string ksefNr = "9990000014-20261206-0001-01";
        _ksefClient.QueryInvoiceMetadataAsync(incrementalFrom, nowUtc, Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>([new(ksefNr, acceptedTs)]));
        _invoiceRepo.GetExistingKsefNumbersAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(StringComparer.Ordinal));
        _ksefClient.DownloadInvoiceXmlAsync(ksefNr, Arg.Any<CancellationToken>())
            .Returns(Result.Success(Encoding.UTF8.GetBytes("<Faktura/>")));
        _uploadHandler.HandleAsync(Arg.Any<UploadInvoiceXmlCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportInvoiceResultDto(
                Guid.NewGuid(), "FV/1", ksefNr, new string('a', 64), 1, "Kuchnia",
                CategorizationSource.SupplierNipRule, PaymentStatus.Unpaid, 100m, "2026/11/a.xml")));

        var sut = CreateSut();
        var incResult = await sut.ExecuteRunAsync(log.Id);

        incResult.IsSuccess.Should().BeTrue();
        config.LastSyncedKsefTimestampUtc.Should().Be(acceptedTs);

        // Historical backfill from 6 months ago must NOT move cursor backwards
        var oldFrom = nowUtc.AddMonths(-6);
        var oldTo = nowUtc.AddMonths(-5);
        var backfillLog = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, oldFrom, oldTo, 1, nowUtc);
        _syncLogRepo.GetByIdAsync(backfillLog.Id, Arg.Any<CancellationToken>()).Returns(backfillLog);
        _ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()));

        await sut.ExecuteRunAsync(backfillLog.Id);
        config.LastSyncedKsefTimestampUtc.Should().Be(acceptedTs);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-05")]
    public async Task ExecuteRunAsync_MetadataFirst_SkipsExistingWithoutDownloadingXml()
    {
        // UT-SYNC-05
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var config = CreateConfiguredKsef();
        _configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var log = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, nowUtc.AddHours(-1), nowUtc, 1, nowUtc);
        _syncLogRepo.GetByIdAsync(log.Id, Arg.Any<CancellationToken>()).Returns(log);

        var metadata = Enumerable.Range(1, 5)
            .Select(i => new KsefInvoiceMetadataDto($"9990000014-20261206-000{i}-01", nowUtc.AddMinutes(-i)))
            .ToList();

        _ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(metadata));

        // 4 already exist, only #5 is missing
        _invoiceRepo.GetExistingKsefNumbersAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(metadata.Take(4).Select(x => x.KsefNumber), StringComparer.Ordinal));

        _ksefClient.DownloadInvoiceXmlAsync("9990000014-20261206-0005-01", Arg.Any<CancellationToken>())
            .Returns(Result.Success(Encoding.UTF8.GetBytes("<Faktura/>")));
        _uploadHandler.HandleAsync(Arg.Any<UploadInvoiceXmlCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportInvoiceResultDto(
                Guid.NewGuid(), "FV/5", "9990000014-20261206-0005-01", new string('b', 64), 1, "Kuchnia",
                CategorizationSource.SupplierNipRule, PaymentStatus.Unpaid, 50m, "2026/12/b.xml")));

        var sut = CreateSut();
        var result = await sut.ExecuteRunAsync(log.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.FetchedCount.Should().Be(5);
        result.Value.SkippedDuplicateCount.Should().Be(4);
        result.Value.ImportedCount.Should().Be(1);
        await _ksefClient.Received(1).DownloadInvoiceXmlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        // When all 5 exist -> 0 XML downloads
        _ksefClient.ClearReceivedCalls();
        var log2 = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, nowUtc.AddHours(-1), nowUtc, 1, nowUtc);
        _syncLogRepo.GetByIdAsync(log2.Id, Arg.Any<CancellationToken>()).Returns(log2);
        _invoiceRepo.GetExistingKsefNumbersAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(metadata.Select(x => x.KsefNumber), StringComparer.Ordinal));

        var result2 = await sut.ExecuteRunAsync(log2.Id);
        result2.IsSuccess.Should().BeTrue();
        result2.Value.SkippedDuplicateCount.Should().Be(5);
        result2.Value.ImportedCount.Should().Be(0);
        await _ksefClient.DidNotReceive().DownloadInvoiceXmlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-08")]
    public async Task ExecuteRunAsync_BoundsXmlDownloadsToMaxConfiguredConcurrency()
    {
        // UT-SYNC-06
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var config = CreateConfiguredKsef();
        _configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var log = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, nowUtc.AddDays(-10), nowUtc, 1, nowUtc);
        _syncLogRepo.GetByIdAsync(log.Id, Arg.Any<CancellationToken>()).Returns(log);

        var metadata = Enumerable.Range(1, 8)
            .Select(i => new KsefInvoiceMetadataDto($"9990000014-20261206-100{i}-01", nowUtc.AddMinutes(-i)))
            .ToList();

        _ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(metadata));
        _invoiceRepo.GetExistingKsefNumbersAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(StringComparer.Ordinal));

        var currentActive = 0;
        var maxObserved = 0;
        var gateLock = new object();

        _ksefClient.DownloadInvoiceXmlAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                var active = Interlocked.Increment(ref currentActive);
                lock (gateLock)
                {
                    if (active > maxObserved) maxObserved = active;
                }

                await Task.Delay(35);
                Interlocked.Decrement(ref currentActive);
                return Result.Success(Encoding.UTF8.GetBytes("<Faktura/>"));
            });

        _uploadHandler.HandleAsync(Arg.Any<UploadInvoiceXmlCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportInvoiceResultDto(
                Guid.NewGuid(), "FV/X", null, new string('c', 64), 1, "Kuchnia",
                CategorizationSource.FallbackUnassigned, PaymentStatus.Unpaid, 10m, "2026/12/c.xml")));

        var sut = CreateSut(maxConcurrentDownloads: 2);
        var result = await sut.ExecuteRunAsync(log.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.ImportedCount.Should().Be(8);
        maxObserved.Should().BeLessOrEqualTo(2);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-09")]
    public async Task ExecuteRunAsync_SingleInvoiceFailure_IsolatesErrorContinuesAndGuardsIncrementalCursor()
    {
        // UT-SYNC-07
        var initialCursor = new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var config = CreateConfiguredKsef(initialCursor);
        _configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var log = KsefSyncLog.CreateQueued(KsefSyncMode.Incremental, initialCursor.AddMinutes(-15), nowUtc, 1, nowUtc);
        _syncLogRepo.GetByIdAsync(log.Id, Arg.Any<CancellationToken>()).Returns(log);

        var ts1 = new DateTime(2026, 12, 6, 9, 10, 0, DateTimeKind.Utc);
        var ts2Failed = new DateTime(2026, 12, 6, 9, 20, 0, DateTimeKind.Utc);
        var ts3AfterFail = new DateTime(2026, 12, 6, 9, 30, 0, DateTimeKind.Utc);

        var metadata = new List<KsefInvoiceMetadataDto>
        {
            new("9990000014-20261206-A1-01", ts1),
            new("9990000014-20261206-A2-01", ts2Failed),
            new("9990000014-20261206-A3-01", ts3AfterFail)
        };

        _ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(metadata));
        _invoiceRepo.GetExistingKsefNumbersAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<string>(StringComparer.Ordinal));

        _ksefClient.DownloadInvoiceXmlAsync("9990000014-20261206-A1-01", Arg.Any<CancellationToken>())
            .Returns(Result.Success(Encoding.UTF8.GetBytes("<F1/>")));
        _ksefClient.DownloadInvoiceXmlAsync("9990000014-20261206-A2-01", Arg.Any<CancellationToken>())
            .Returns(Result.Failure<byte[]>(DomainErrors.KsefApi.SyncFailed("HTTP 500")));
        _ksefClient.DownloadInvoiceXmlAsync("9990000014-20261206-A3-01", Arg.Any<CancellationToken>())
            .Returns(Result.Success(Encoding.UTF8.GetBytes("<F3/>")));

        _uploadHandler.HandleAsync(Arg.Any<UploadInvoiceXmlCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportInvoiceResultDto(
                Guid.NewGuid(), "FV/OK", null, new string('d', 64), 1, "Kuchnia",
                CategorizationSource.FallbackUnassigned, PaymentStatus.Unpaid, 10m, "2026/12/d.xml")));

        var sut = CreateSut();
        var result = await sut.ExecuteRunAsync(log.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(SyncStatus.PartiallyFailed);
        result.Value.ImportedCount.Should().Be(2);
        result.Value.FailedCount.Should().Be(1);
        result.Value.ErrorMessage.Should().Contain("9990000014-20261206-A2-01");

        // Cursor must NOT advance to or past ts2Failed (must stay strictly before ts2Failed and >= ts1)
        config.LastSyncedKsefTimestampUtc.Should().NotBeNull();
        config.LastSyncedKsefTimestampUtc!.Value.Should().BeOnOrAfter(ts1);
        config.LastSyncedKsefTimestampUtc!.Value.Should().BeBefore(ts2Failed);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-03")]
    public async Task ExecuteRunAsync_BackfillResumesFromLastCompletedChunkEndUtc()
    {
        // UT-SYNC-08
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var config = CreateConfiguredKsef();
        _configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(config);

        var start = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc); // 75 days = 3 chunks
        var chunks = KsefDateWindowChunker.Split(start, end);
        chunks.Should().HaveCount(3);

        var log = KsefSyncLog.CreateQueued(KsefSyncMode.Backfill, start, end, chunks.Count, nowUtc);
        log.RecordChunkCheckpoint(chunks[0].ToUtc, fetchedDelta: 4, importedDelta: 4, skippedDuplicateDelta: 0, failedDelta: 0, null, nowUtc);
        _syncLogRepo.GetByIdAsync(log.Id, Arg.Any<CancellationToken>()).Returns(log);

        var queriedRanges = new List<(DateTime From, DateTime To)>();
        _ksefClient.QueryInvoiceMetadataAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                queriedRanges.Add((call.ArgAt<DateTime>(0), call.ArgAt<DateTime>(1)));
                return Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>());
            });

        var sut = CreateSut();
        var result = await sut.ExecuteRunAsync(log.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.CompletedChunks.Should().Be(3);
        result.Value.FetchedCount.Should().Be(4);
        queriedRanges.Should().HaveCount(2);
        queriedRanges[0].Should().Be(chunks[1]);
        queriedRanges[1].Should().Be(chunks[2]);
    }
}
