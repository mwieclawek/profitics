using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;
using Profitics.Infrastructure.Csv;
using Profitics.Infrastructure.Ksef;
using Profitics.Infrastructure.Seeding;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Seeding;

public sealed partial class DemoGeneratorsTests
{
    private static readonly DateOnly FixedToday = new(2026, 11, 30);

    [GeneratedRegex("""^"[1-9]\.\d{2}\.\d{4}",""", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex SingleDigitDayRowRegex();

    [Fact]
    public void SyntheticKsefXmlGenerator_Generate_ProducesValidUtf8XmlsForBothSchemasAndValid999Nips()
    {
        // Arrange
        var parser = new KsefXmlParser();

        // Act
        var documents = SyntheticKsefXmlGenerator.Generate(FixedToday);

        // Assert
        documents.Should().NotBeEmpty();

        var parsedInvoices = new List<ParsedInvoiceDto>(documents.Count);
        foreach (var doc in documents)
        {
            HasUtf8Bom(doc.XmlBytes).Should().BeFalse($"file {doc.FileName} should be UTF-8 without BOM");

            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            Action actDecode = () => _ = strictUtf8.GetString(doc.XmlBytes);
            actDecode.Should().NotThrow();

            var parseResult = parser.Parse(doc.XmlBytes);
            parseResult.IsSuccess.Should().BeTrue(
                $"synthetic KSeF XML '{doc.FileName}' must parse cleanly, but failed: {(parseResult.IsFailure ? parseResult.Error.Message : string.Empty)}");

            var parsed = parseResult.Value;
            parsed.SupplierNip.Should().StartWith("999");
            Nip.Create(parsed.SupplierNip).IsSuccess.Should().BeTrue();
            parsed.BuyerNip.Should().Be(SyntheticKsefXmlGenerator.BuyerNip);
            Nip.Create(parsed.BuyerNip).IsSuccess.Should().BeTrue();
            parsed.Lines.Should().NotBeEmpty();
            parsedInvoices.Add(parsed);
        }

        parsedInvoices.Select(x => x.SchemaVersion).Should().Contain("FA (2)");
        parsedInvoices.Select(x => x.SchemaVersion).Should().Contain("FA (3)");
        parsedInvoices.Should().Contain(x => x.IsInitiallyPaid);
        parsedInvoices.Should().Contain(x => !x.IsInitiallyPaid && x.DueDate < FixedToday);
        parsedInvoices.Should().Contain(x => !x.IsInitiallyPaid && x.DueDate >= FixedToday);
        parsedInvoices.Should().Contain(x => x.KsefNumber == null);
        parsedInvoices.Should().Contain(x => x.SupplierNip == SyntheticKsefXmlGenerator.MakroMixNip);
        parsedInvoices.Should().Contain(x => x.SupplierNip == SyntheticKsefXmlGenerator.BrowarNip && x.DueDate == x.IssueDate.AddDays(21) && !x.IsDueDateEstimated);
    }

    [Fact]
    public void SyntheticKsefXmlGenerator_Generate_IncludesSequentialUnitPriceHikesAboveFivePercent()
    {
        // Arrange
        var parser = new KsefXmlParser();
        var documents = SyntheticKsefXmlGenerator.Generate(FixedToday);
        var parsedInvoices = documents
            .Select(d => parser.Parse(d.XmlBytes).Value)
            .OrderBy(i => i.IssueDate)
            .ToList();

        // Act
        var sequentialAlerts = new List<(string SupplierNip, string NormalizedProduct, decimal ChangePercent)>();
        var lastPrices = new Dictionary<(string Nip, string ProductKey, string Unit), decimal>();

        foreach (var invoice in parsedInvoices)
        {
            foreach (var line in invoice.Lines)
            {
                var key = (invoice.SupplierNip, ProductNameNormalizer.NormalizeKey(line.ProductName), line.UnitOfMeasure);
                if (lastPrices.TryGetValue(key, out var previousPrice) && previousPrice > 0m)
                {
                    var pct = decimal.Round(((line.UnitNetPrice - previousPrice) / previousPrice) * 100m, 2, MidpointRounding.AwayFromZero);
                    if (pct > 5.00m)
                    {
                        sequentialAlerts.Add((invoice.SupplierNip, key.Item2, pct));
                    }
                }

                lastPrices[key] = line.UnitNetPrice;
            }
        }

        // Assert
        sequentialAlerts.Count.Should().BeGreaterThanOrEqualTo(4);
        sequentialAlerts.Select(a => a.NormalizedProduct).Should().Contain(new[]
        {
            "FILET Z ŁOSOSIA ŚWIEŻY",
            "MASŁO EKSTRA 82%",
            "KAWA ZIARNISTA ARABICA 1KG",
            "PIWO RZEMIEŚLNICZE IPA 30L"
        });
        sequentialAlerts.Should().OnlyContain(a => a.ChangePercent > 5.00m);
    }

    [Fact]
    public void SyntheticGoPosCsvGenerator_Generate_ProducesValid10ColumnCsvWithRequiredEdgeCases()
    {
        // Arrange
        var importer = new GoPosCsvImporter();

        // Act
        var csvBytes = SyntheticGoPosCsvGenerator.Generate(FixedToday);

        // Assert raw formatting invariants
        HasUtf8Bom(csvBytes).Should().BeFalse();
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var csvText = strictUtf8.GetString(csvBytes);

        var headerLine = csvText.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)[0];
        headerLine.Should().Be("Data utworzenia,Numer rachunku,Produkt,\"Ilość sprzedanych\",\"Wartość sprzedaży\",\"Wartość sprzedaży netto\",\"Wartość zniżek\",\"Wartość bez zniżek\",\"Zysk\",\"Koszt\"");

        SingleDigitDayRowRegex().IsMatch(csvText).Should().BeTrue("GoPOS CSV must contain unpadded single-digit day dates like '3.09.2026'");
        csvText.Should().Contain("\"0,5\"");
        csvText.Should().Contain("\"Karafka wody.\"");
        csvText.Should().Contain("\"Napiwek\"");
        csvText.Should().Contain("\"-12,22\"");

        // Assert importer parses every generated row cleanly
        var parseResult = importer.Parse(csvBytes);
        parseResult.IsSuccess.Should().BeTrue(
            $"synthetic GoPOS CSV must parse cleanly, but failed: {(parseResult.IsFailure ? parseResult.Error.Message : string.Empty)}");

        var parsed = parseResult.Value;
        parsed.DateFrom.Should().Be(FixedToday.AddDays(-89));
        parsed.DateTo.Should().Be(FixedToday);
        parsed.Rows.Should().Contain(r => r.ProductName == "Karafka wody" && r.NormalizedProductName == "KARAFKA WODY" && r.Quantity == 0.5m);
        parsed.Rows.Should().Contain(r => r.NormalizedProductName == "NAPIWEK");
        parsed.Rows.Should().Contain(r =>
            r.NormalizedProductName == "DANIE OBIADOWE" &&
            r.NetSales == 0.00m &&
            r.DiscountAmount == 66.00m &&
            r.PosProfit == -12.22m &&
            r.TheoreticalCost == 12.22m);
    }

    [Fact]
    public async Task DemoDataSeeder_WhenDisabled_DoesNotTouchRepositoriesOrHandlers()
    {
        // Arrange
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var salesRepo = Substitute.For<ISalesRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var uploadHandler = Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var paymentHandler = Substitute.For<ICommandHandler<RecordPartialPaymentCommand, UnitValue>>();
        var csvHandler = Substitute.For<ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>>();

        var seeder = new DemoDataSeeder(
            Options.Create(new DemoModeOptions { Enabled = false }),
            timeProvider,
            invoiceRepo,
            ruleRepo,
            salesRepo,
            unitOfWork,
            uploadHandler,
            paymentHandler,
            csvHandler,
            NullLogger<DemoDataSeeder>.Instance);

        // Act
        await seeder.SeedAsync();

        // Assert
        await invoiceRepo.DidNotReceive().AnyInvoicesExistAsync(Arg.Any<CancellationToken>());
        await salesRepo.DidNotReceive().AnySalesExistAsync(Arg.Any<CancellationToken>());
        await uploadHandler.DidNotReceiveWithAnyArgs().HandleAsync(default!, default);
        await csvHandler.DidNotReceiveWithAnyArgs().HandleAsync(default!, default);
    }

    [Fact]
    public async Task DemoDataSeeder_WhenEnabledAndDatabaseEmpty_SeedsRulesInvoicesPartialPaymentAndSales()
    {
        // Arrange
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var salesRepo = Substitute.For<ISalesRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var uploadHandler = Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var paymentHandler = Substitute.For<ICommandHandler<RecordPartialPaymentCommand, UnitValue>>();
        var csvHandler = Substitute.For<ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>>();

        invoiceRepo.AnyInvoicesExistAsync(Arg.Any<CancellationToken>()).Returns(false);
        salesRepo.AnySalesExistAsync(Arg.Any<CancellationToken>()).Returns(false);
        ruleRepo.GetAllAsync(false, Arg.Any<CancellationToken>()).Returns(Array.Empty<CategorizationRule>());

        var capturedRules = new List<CategorizationRule>();
        await ruleRepo.AddAsync(Arg.Do<CategorizationRule>(r => capturedRules.Add(r)), Arg.Any<CancellationToken>());

        uploadHandler
            .HandleAsync(Arg.Any<UploadInvoiceXmlCommand>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var cmd = callInfo.Arg<UploadInvoiceXmlCommand>();
                return Result.Success(new ImportInvoiceResultDto(
                    Guid.NewGuid(),
                    cmd.FileName,
                    cmd.ExplicitKsefNumber,
                    new string('a', 64),
                    CostCategory.KitchenId,
                    "Kuchnia",
                    CategorizationSource.SupplierNipRule,
                    PaymentStatus.Unpaid,
                    1000.00m,
                    $"2026/11/{cmd.FileName}"));
            });

        paymentHandler
            .HandleAsync(Arg.Any<RecordPartialPaymentCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(UnitValue.Value));

        csvHandler
            .HandleAsync(Arg.Any<ImportGoPosCsvCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportSalesResultDto(
                Guid.NewGuid(),
                "gopos-sprzedaz-demo-90dni.csv",
                new string('b', 64),
                "2026/11/demo.csv",
                FixedToday.AddDays(-89),
                FixedToday,
                1000,
                1000,
                0,
                2)));

        var seeder = new DemoDataSeeder(
            Options.Create(new DemoModeOptions { Enabled = true }),
            timeProvider,
            invoiceRepo,
            ruleRepo,
            salesRepo,
            unitOfWork,
            uploadHandler,
            paymentHandler,
            csvHandler,
            NullLogger<DemoDataSeeder>.Instance);

        var expectedInvoices = SyntheticKsefXmlGenerator.Generate(FixedToday);

        // Act
        await seeder.SeedAsync();

        // Assert: 5 supplier NIP rules + 14 demo product keyword rules (9990000072 MakroMix intentionally omitted to showcase keyword rules)
        capturedRules.Should().HaveCount(19);
        capturedRules.Count(r => r.RuleType == RuleType.SupplierNip).Should().Be(5);
        capturedRules.Count(r => r.RuleType == RuleType.ProductKeyword).Should().Be(14);
        capturedRules.Select(r => r.Pattern).Should().NotContain(SyntheticKsefXmlGenerator.MakroMixNip);
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());

        await uploadHandler.Received(expectedInvoices.Count).HandleAsync(
            Arg.Is<UploadInvoiceXmlCommand>(c => c.IngestionSource == IngestionSource.DemoSeeder),
            Arg.Any<CancellationToken>());

        await paymentHandler.Received(expectedInvoices.Count(d => d.MarkAsPartiallyPaidInDemo)).HandleAsync(
            Arg.Is<RecordPartialPaymentCommand>(p => p.Amount == 400.00m),
            Arg.Any<CancellationToken>());

        await csvHandler.Received(1).HandleAsync(
            Arg.Is<ImportGoPosCsvCommand>(c => c.FileName == "gopos-sprzedaz-demo-90dni.csv" && c.CsvBytes.Length > 0),
            Arg.Any<CancellationToken>());
    }

    private static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
}
