using System.Text;
using FluentAssertions;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Import;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class SyncKsefInvoicesCommandHandlerTests
{
    private readonly IKsefClient _ksefClient = Substitute.For<IKsefClient>();
    private readonly IKsefSyncLogRepository _syncLogRepository = Substitute.For<IKsefSyncLogRepository>();
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _uploadHandler =
        Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero));

    private SyncKsefInvoicesCommandHandler CreateSut() =>
        new(
            _ksefClient,
            _syncLogRepository,
            _uploadHandler,
            _unitOfWork,
            _timeProvider,
            NullLogger<SyncKsefInvoicesCommandHandler>.Instance);

    [Fact]
    public async Task HandleAsync_WithPreviousSyncTimestamp_QueriesWithFiveMinuteOverlapBuffer()
    {
        // Arrange
        var lastSuccessUtc = new DateTime(2026, 10, 15, 11, 45, 0, DateTimeKind.Utc);
        var expectedSinceUtc = new DateTime(2026, 10, 15, 11, 40, 0, DateTimeKind.Utc);
        var expectedUntilUtc = new DateTime(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

        _syncLogRepository.GetLastSuccessfulSyncUtcAsync(Arg.Any<CancellationToken>()).Returns(lastSuccessUtc);
        _ksefClient
            .FetchIncomingInvoicesAsync(expectedSinceUtc, expectedUntilUtc, Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(
            [
                new KsefFetchedInvoiceDto("9990000014-20261015-0001-01", expectedUntilUtc, Encoding.UTF8.GetBytes("<a/>")),
                new KsefFetchedInvoiceDto("9990000014-20261015-0002-01", expectedUntilUtc, Encoding.UTF8.GetBytes("<b/>"))
            ]));

        _uploadHandler
            .HandleAsync(Arg.Is<UploadInvoiceXmlCommand>(c => c.ExplicitKsefNumber == "9990000014-20261015-0001-01"), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportInvoiceResultDto(
                Guid.NewGuid(),
                "FV/1",
                "9990000014-20261015-0001-01",
                new string('1', 64),
                1,
                "Kuchnia",
                CategorizationSource.SupplierNipRule,
                PaymentStatus.Unpaid,
                100.00m,
                "2026/10/1.xml")));

        _uploadHandler
            .HandleAsync(Arg.Is<UploadInvoiceXmlCommand>(c => c.ExplicitKsefNumber == "9990000014-20261015-0002-01"), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<ImportInvoiceResultDto>(DomainErrors.Invoice.DuplicateKsefNumber("9990000014-20261015-0002-01")));

        KsefSyncLog? savedLog = null;
        await _syncLogRepository.AddAsync(Arg.Do<KsefSyncLog>(l => savedLog = l), Arg.Any<CancellationToken>());

        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new SyncKsefInvoicesCommand());

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(SyncStatus.Succeeded);
        result.Value.FetchedCount.Should().Be(2);
        result.Value.ImportedCount.Should().Be(1);
        result.Value.SkippedDuplicateCount.Should().Be(1);
        result.Value.FailedCount.Should().Be(0);

        await _ksefClient.Received(1).FetchIncomingInvoicesAsync(expectedSinceUtc, expectedUntilUtc, Arg.Any<CancellationToken>());
        savedLog.Should().NotBeNull();
        savedLog!.Status.Should().Be(SyncStatus.Succeeded);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_OnInitialRunWithoutHistory_LooksBack30DaysPlus5MinOverlap()
    {
        // Arrange
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var expectedSinceUtc = utcNow.AddDays(-30).AddMinutes(-5);

        _syncLogRepository.GetLastSuccessfulSyncUtcAsync(Arg.Any<CancellationToken>()).Returns((DateTime?)null);
        _ksefClient
            .FetchIncomingInvoicesAsync(expectedSinceUtc, utcNow, Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(Array.Empty<KsefFetchedInvoiceDto>()));

        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new SyncKsefInvoicesCommand());

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(SyncStatus.Succeeded);
        await _ksefClient.Received(1).FetchIncomingInvoicesAsync(expectedSinceUtc, utcNow, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_WhenKsefApiFails_PersistsFailedSyncLogAndReturnsError()
    {
        // Arrange
        _syncLogRepository.GetLastSuccessfulSyncUtcAsync(Arg.Any<CancellationToken>()).Returns((DateTime?)null);
        _ksefClient
            .FetchIncomingInvoicesAsync(Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<IReadOnlyList<KsefFetchedInvoiceDto>>(DomainErrors.KsefApi.SyncFailed("HTTP 503")));

        KsefSyncLog? savedLog = null;
        await _syncLogRepository.AddAsync(Arg.Do<KsefSyncLog>(l => savedLog = l), Arg.Any<CancellationToken>());

        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new SyncKsefInvoicesCommand());

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KsefApi.SyncFailed");
        savedLog.Should().NotBeNull();
        savedLog!.Status.Should().Be(SyncStatus.Failed);
        savedLog.ErrorMessage.Should().Contain("HTTP 503");
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
