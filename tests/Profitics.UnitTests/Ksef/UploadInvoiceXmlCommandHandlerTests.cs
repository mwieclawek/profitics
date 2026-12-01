using System.Security.Cryptography;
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

public sealed class UploadInvoiceXmlCommandHandlerTests
{
    private readonly IKsefXmlParser _xmlParser = Substitute.For<IKsefXmlParser>();
    private readonly IInvoiceRepository _invoiceRepository = Substitute.For<IInvoiceRepository>();
    private readonly IBlobStorageService _blobStorageService = Substitute.For<IBlobStorageService>();
    private readonly ICategorizationEngine _categorizationEngine = Substitute.For<ICategorizationEngine>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 10, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly UploadInvoiceXmlCommandHandler _sut;

    public UploadInvoiceXmlCommandHandlerTests()
    {
        _sut = new UploadInvoiceXmlCommandHandler(
            _xmlParser,
            _invoiceRepository,
            _blobStorageService,
            _categorizationEngine,
            _unitOfWork,
            _timeProvider,
            NullLogger<UploadInvoiceXmlCommandHandler>.Instance);
    }

    [Fact]
    public async Task HandleAsync_DuplicateXmlHash_ShortCircuitsBeforeParsingBlobAndDb()
    {
        // UT-KSEF-08
        var xmlBytes = Encoding.UTF8.GetBytes("<Faktura>sample</Faktura>");
        var expectedHash = Convert.ToHexString(SHA256.HashData(xmlBytes)).ToLowerInvariant();

        _invoiceRepository
            .ExistsByXmlHashAsync(expectedHash, Arg.Any<CancellationToken>())
            .Returns(true);

        var command = new UploadInvoiceXmlCommand("invoice.xml", xmlBytes);

        var result = await _sut.HandleAsync(command);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Invoice.DuplicateXmlHash");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        _xmlParser.DidNotReceiveWithAnyArgs().Parse(default!, default);
        await _blobStorageService.DidNotReceiveWithAnyArgs().UploadAsync(default!, default!, default!, default!, default);
        await _invoiceRepository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task HandleAsync_DuplicateKsefNumber_ShortCircuitsBeforeBlobUploadAndSave()
    {
        var xmlBytes = Encoding.UTF8.GetBytes("<Faktura>sample</Faktura>");
        var hash = Convert.ToHexString(SHA256.HashData(xmlBytes)).ToLowerInvariant();
        const string ksefNumber = "9990000014-20261015-ABCDEF123456-01";

        _invoiceRepository.ExistsByXmlHashAsync(hash, Arg.Any<CancellationToken>()).Returns(false);
        _xmlParser.Parse(xmlBytes, null).Returns(CreateParsedDto(hash, ksefNumber));
        _invoiceRepository.ExistsByKsefNumberAsync(ksefNumber, Arg.Any<CancellationToken>()).Returns(true);

        var result = await _sut.HandleAsync(new UploadInvoiceXmlCommand("invoice.xml", xmlBytes));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Invoice.DuplicateKsefNumber");
        result.Error.Type.Should().Be(ErrorType.Conflict);

        await _blobStorageService.DidNotReceiveWithAnyArgs().UploadAsync(default!, default!, default!, default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task HandleAsync_BlobUploadFails_DoesNotPersistInvoice()
    {
        var xmlBytes = Encoding.UTF8.GetBytes("<Faktura>valid</Faktura>");
        var hash = Convert.ToHexString(SHA256.HashData(xmlBytes)).ToLowerInvariant();

        _invoiceRepository.ExistsByXmlHashAsync(hash, Arg.Any<CancellationToken>()).Returns(false);
        _xmlParser.Parse(xmlBytes, null).Returns(CreateParsedDto(hash, null));
        _blobStorageService
            .UploadAsync(BlobContainers.RawInvoices, $"2026/10/{hash}.xml", xmlBytes, "application/xml", Arg.Any<CancellationToken>())
            .Returns(Result.Failure<string>(DomainErrors.Storage.UploadFailed("Azurite offline")));

        var result = await _sut.HandleAsync(new UploadInvoiceXmlCommand("invoice.xml", xmlBytes));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Storage.UploadFailed");
        await _invoiceRepository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task HandleAsync_ValidXml_UploadsBlobCategorizesAndPersistsAtomically()
    {
        var xmlBytes = Encoding.UTF8.GetBytes("<Faktura>valid</Faktura>");
        var hash = Convert.ToHexString(SHA256.HashData(xmlBytes)).ToLowerInvariant();
        const string ksefNumber = "9990000014-20261015-ABCDEF123456-01";
        var expectedBlobPath = $"2026/10/{hash}.xml";

        _invoiceRepository.ExistsByXmlHashAsync(hash, Arg.Any<CancellationToken>()).Returns(false);
        _xmlParser.Parse(xmlBytes, ksefNumber).Returns(CreateParsedDto(hash, ksefNumber));
        _invoiceRepository.ExistsByKsefNumberAsync(ksefNumber, Arg.Any<CancellationToken>()).Returns(false);
        _blobStorageService
            .UploadAsync(BlobContainers.RawInvoices, expectedBlobPath, xmlBytes, "application/xml", Arg.Any<CancellationToken>())
            .Returns(Result.Success(expectedBlobPath));
        _categorizationEngine
            .CategorizeAsync(Arg.Any<Invoice>(), Arg.Any<CancellationToken>())
            .Returns(new CategorizationDecisionDto(CostCategory.KitchenId, CategorizationSource.SupplierNipRule, "NIP match"));
        _invoiceRepository
            .GetCategoryNameAsync(CostCategory.KitchenId, Arg.Any<CancellationToken>())
            .Returns("Kuchnia");

        var result = await _sut.HandleAsync(new UploadInvoiceXmlCommand("fv1.xml", xmlBytes, ksefNumber));

        result.IsSuccess.Should().BeTrue();
        result.Value.InvoiceNumber.Should().Be("FV/2026/10/01");
        result.Value.KsefNumber.Should().Be(ksefNumber);
        result.Value.CategoryId.Should().Be(CostCategory.KitchenId);
        result.Value.CategoryName.Should().Be("Kuchnia");
        result.Value.CategorizationSource.Should().Be(CategorizationSource.SupplierNipRule);
        result.Value.PaymentStatus.Should().Be(PaymentStatus.Unpaid);
        result.Value.RawXmlBlobPath.Should().Be(expectedBlobPath);

        await _invoiceRepository.Received(1).AddAsync(
            Arg.Is<Invoice>(inv => inv.Lines.Count == 1 && inv.CategoryId == CostCategory.KitchenId),
            Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BatchHandler_MixedResults_AggregatesImportedDuplicatesAndFailures()
    {
        var singleHandler = Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var batchSut = new UploadInvoiceBatchCommandHandler(
            singleHandler,
            NullLogger<UploadInvoiceBatchCommandHandler>.Instance);

        var importedDto = new ImportInvoiceResultDto(
            Guid.NewGuid(),
            "FV/1",
            null,
            new string('a', 64),
            CostCategory.KitchenId,
            "Kuchnia",
            CategorizationSource.SupplierNipRule,
            PaymentStatus.Unpaid,
            123.00m,
            "2026/10/aaa.xml");

        singleHandler.HandleAsync(Arg.Is<UploadInvoiceXmlCommand>(c => c.FileName == "ok.xml"), Arg.Any<CancellationToken>())
            .Returns(Result.Success(importedDto));
        singleHandler.HandleAsync(Arg.Is<UploadInvoiceXmlCommand>(c => c.FileName == "dup.xml"), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<ImportInvoiceResultDto>(DomainErrors.Invoice.DuplicateXmlHash(new string('b', 64))));
        singleHandler.HandleAsync(Arg.Is<UploadInvoiceXmlCommand>(c => c.FileName == "bad.xml"), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<ImportInvoiceResultDto>(DomainErrors.KsefXml.InvalidStructure("Bad tag")));

        var batchCommand = new UploadInvoiceBatchCommand(
        [
            new UploadXmlFilePayload("ok.xml", "<Faktura/>"u8.ToArray()),
            new UploadXmlFilePayload("dup.xml", "<Faktura/>"u8.ToArray()),
            new UploadXmlFilePayload("bad.xml", "<Bad/>"u8.ToArray())
        ]);

        var result = await batchSut.HandleAsync(batchCommand);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalFiles.Should().Be(3);
        result.Value.ImportedCount.Should().Be(1);
        result.Value.SkippedDuplicateCount.Should().Be(1);
        result.Value.FailedCount.Should().Be(1);
        result.Value.ImportedInvoices.Should().ContainSingle();
        result.Value.Failures.Should().HaveCount(2);
        result.Value.Failures.Should().ContainSingle(f => f.FileName == "dup.xml" && f.IsDuplicate);
        result.Value.Failures.Should().ContainSingle(f => f.FileName == "bad.xml" && !f.IsDuplicate);
    }

    private static ParsedInvoiceDto CreateParsedDto(string hash, string? ksefNumber) =>
        new(
            "FA (2)",
            ksefNumber,
            hash,
            "FV/2026/10/01",
            "9990000014",
            "GastroHurt Sp. z o.o. - DEMO",
            "9990000089",
            new DateOnly(2026, 10, 15),
            new DateOnly(2026, 10, 15),
            new DateOnly(2026, 10, 29),
            false,
            "PLN",
            100.00m,
            23.00m,
            123.00m,
            false,
            [
                new ParsedInvoiceLineDto(1, "Filet z łososia", "kg", 2m, 50m, 100m, "23", 23m, 123m)
            ]);
}
