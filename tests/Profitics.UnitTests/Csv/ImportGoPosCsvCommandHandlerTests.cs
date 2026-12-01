using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Sales;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Csv;

public sealed class ImportGoPosCsvCommandHandlerTests
{
    private readonly IGoPosCsvImporter _csvImporter = Substitute.For<IGoPosCsvImporter>();
    private readonly ISalesRepository _salesRepository = Substitute.For<ISalesRepository>();
    private readonly IBlobStorageService _blobStorageService = Substitute.For<IBlobStorageService>();
    private readonly ISalesCategoryResolver _categoryResolver = Substitute.For<ISalesCategoryResolver>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 9, 5, 10, 15, 0, TimeSpan.Zero));

    private ImportGoPosCsvCommandHandler CreateSut() => new(
        _csvImporter,
        _salesRepository,
        _blobStorageService,
        _categoryResolver,
        _unitOfWork,
        _timeProvider);

    [Fact]
    public async Task HandleAsync_WhenDuplicateSha256HashExists_ShouldShortCircuitBeforeParsingAndBlobUpload()
    {
        // Arrange - UT-CSV-06
        var csvBytes = Encoding.UTF8.GetBytes("Data utworzenia,Produkt,Wartość sprzedaży netto\r\n3.09.2026,Kawa,10,00\r\n");
        var expectedHash = Convert.ToHexString(SHA256.HashData(csvBytes)).ToLowerInvariant();

        _salesRepository.ExistsBatchByHashAsync(expectedHash, Arg.Any<CancellationToken>())
            .Returns(true);

        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new ImportGoPosCsvCommand("gopos.csv", csvBytes));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesCsv.DuplicateFile");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        _csvImporter.DidNotReceiveWithAnyArgs().Parse(default!, default);
        await _blobStorageService.DidNotReceiveWithAnyArgs().UploadAsync(default!, default!, default!, default!, default);
        await _salesRepository.DidNotReceiveWithAnyArgs().AddBatchAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task HandleAsync_WithEmptyCsvBytes_ShouldReturnEmptyFileValidationError()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new ImportGoPosCsvCommand("empty.csv", Array.Empty<byte>()));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesCsv.EmptyFile");
        result.Error.Type.Should().Be(ErrorType.Validation);
        await _salesRepository.DidNotReceiveWithAnyArgs().ExistsBatchByHashAsync(default!, default);
    }

    [Fact]
    public async Task HandleAsync_WhenBlobUploadFails_ShouldReturnStorageErrorWithoutSavingToDb()
    {
        // Arrange
        var csvBytes = Encoding.UTF8.GetBytes("sample");
        var hash = Convert.ToHexString(SHA256.HashData(csvBytes)).ToLowerInvariant();

        _salesRepository.ExistsBatchByHashAsync(hash, Arg.Any<CancellationToken>()).Returns(false);
        _csvImporter.Parse(csvBytes, null).Returns(Result.Success(new ParsedSalesCsvDto(
            hash,
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 9, 3),
            [
                new ParsedSalesRowDto(
                    new DateOnly(2026, 9, 3),
                    "001",
                    "Kawa",
                    "KAWA",
                    1m,
                    15m,
                    12.20m,
                    0m,
                    15m,
                    9m,
                    3.20m,
                    null)
            ])));

        var storageError = DomainErrors.Storage.UploadFailed("Azurite unavailable");
        _blobStorageService.UploadAsync(
                BlobContainers.RawSalesReports,
                $"2026/09/{hash}.csv",
                csvBytes,
                "text/csv",
                Arg.Any<CancellationToken>())
            .Returns(Result.Failure<string>(storageError));

        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new ImportGoPosCsvCommand("gopos.csv", csvBytes));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(storageError);
        await _salesRepository.DidNotReceiveWithAnyArgs().AddBatchAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task HandleAsync_WithValidCsv_ShouldUploadBlobResolveCategoriesUpsertRecordsAndCommit()
    {
        // Arrange
        var csvBytes = Encoding.UTF8.GetBytes("valid-gopos-csv");
        var hash = Convert.ToHexString(SHA256.HashData(csvBytes)).ToLowerInvariant();
        var activeRules = new List<SalesProductRule>
        {
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "KAWA", SalesCategory.Bar, 10, true, DateTime.UtcNow)
        };

        var parsedDto = new ParsedSalesCsvDto(
            hash,
            new DateOnly(2026, 8, 27),
            new DateOnly(2026, 9, 3),
            [
                new ParsedSalesRowDto(
                    new DateOnly(2026, 8, 27),
                    "00132",
                    "Kawa z mlekiem",
                    "KAWA Z MLEKIEM",
                    2m,
                    26m,
                    21.14m,
                    0m,
                    26m,
                    18.02m,
                    3.12m,
                    null),
                new ParsedSalesRowDto(
                    new DateOnly(2026, 9, 3),
                    "00133",
                    "Nowa pozycja",
                    "NOWA POZYCJA",
                    0.5m,
                    20m,
                    18.52m,
                    0m,
                    20m,
                    12.52m,
                    6.00m,
                    null)
            ]);

        _salesRepository.ExistsBatchByHashAsync(hash, Arg.Any<CancellationToken>()).Returns(false);
        _csvImporter.Parse(csvBytes, null).Returns(Result.Success(parsedDto));
        _blobStorageService.UploadAsync(
                BlobContainers.RawSalesReports,
                $"2026/09/{hash}.csv",
                csvBytes,
                "text/csv",
                Arg.Any<CancellationToken>())
            .Returns(Result.Success($"raw-sales-reports/2026/09/{hash}.csv"));
        _salesRepository.GetProductRulesAsync(true, Arg.Any<CancellationToken>()).Returns(activeRules);
        _categoryResolver.Resolve("KAWA Z MLEKIEM", null, activeRules).Returns(SalesCategory.Bar);
        _categoryResolver.Resolve("NOWA POZYCJA", null, activeRules).Returns(SalesCategory.Unmapped);
        _salesRepository.UpsertRecordsAsync(
                Arg.Any<Guid>(),
                Arg.Is<IReadOnlyList<SalesRecord>>(r => r.Count == 2),
                Arg.Any<CancellationToken>())
            .Returns((1, 1));

        var sut = CreateSut();

        // Act
        var result = await sut.HandleAsync(new ImportGoPosCsvCommand("sprzedaz.csv", csvBytes));

        // Assert
        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;
        dto.FileName.Should().Be("sprzedaz.csv");
        dto.CsvSha256Hash.Should().Be(hash);
        dto.RawCsvBlobPath.Should().Be($"raw-sales-reports/2026/09/{hash}.csv");
        dto.DateFrom.Should().Be(new DateOnly(2026, 8, 27));
        dto.DateTo.Should().Be(new DateOnly(2026, 9, 3));
        dto.TotalRowsParsed.Should().Be(2);
        dto.InsertedCount.Should().Be(1);
        dto.UpdatedCount.Should().Be(1);
        dto.UnmappedProductCount.Should().Be(1);

        await _salesRepository.Received(1).AddBatchAsync(
            Arg.Is<SalesImportBatch>(b => b.ImportedAtUtc == _timeProvider.GetUtcNow().UtcDateTime && b.RowCount == 2),
            Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
