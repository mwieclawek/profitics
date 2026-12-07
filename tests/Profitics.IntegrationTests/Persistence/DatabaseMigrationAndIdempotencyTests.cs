using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Profitics.IntegrationTests.Persistence;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class DatabaseMigrationAndIdempotencyTests : IAsyncLifetime
{
    private readonly MsSqlContainerFixture _fixture;

    public DatabaseMigrationAndIdempotencyTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task IT_SQL_01_Migrations_ShouldCreateSchemaAndSeedSystemCategoriesAndDefaultSalesRules()
    {
        await using var dbContext = _fixture.CreateDbContext();

        var pendingMigrations = await dbContext.Database.GetPendingMigrationsAsync();
        pendingMigrations.Should().BeEmpty();

        var categories = await dbContext.CostCategories
            .OrderBy(c => c.DisplayOrder)
            .ToListAsync();

        categories.Should().HaveCount(7);
        categories.Select(c => c.Code).Should().ContainInOrder(
            CostCategory.KitchenCode,
            CostCategory.BarCode,
            CostCategory.UtilitiesCode,
            CostCategory.RentFixedCode,
            CostCategory.ChemicalsPackagingCode,
            CostCategory.OtherCode,
            CostCategory.UnassignedCode);

        var seededKeywordRulesCount = await dbContext.CategorizationRules.CountAsync();
        seededKeywordRulesCount.Should().Be(0);

        var seededSalesRulesCount = await dbContext.SalesProductRules.CountAsync();
        seededSalesRulesCount.Should().Be(20);
    }

    [Fact]
    public async Task IT_SQL_02_InvoiceImport_ShouldEnforceXmlSha256AndFilteredKsefNumberIdempotency()
    {
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var blobStorage = new InMemoryBlobStorageService();
        await using var sp = _fixture.BuildServiceProvider(fixedTime, blobStorage);
        await using var scope = sp.CreateAsyncScope();

        var handler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();

        var xml1 = TestDataFactory.BuildKsefFa2Xml(
            invoiceNumber: "FV/2026/10/001",
            supplierNip: "9990000014",
            supplierName: "GastroHurt Sp. z o.o. - DEMO",
            issueDate: new DateOnly(2026, 10, 10),
            dueDate: new DateOnly(2026, 10, 24),
            lines: [new TestDataFactory.TestInvoiceLineInput("Filet z łososia świeży", "kg", 10m, 50.00m)],
            ksefNumber: "9990000014-20261010-AABBCCDDEEFF-01");

        // First upload succeeds
        var first = await handler.HandleAsync(new UploadInvoiceXmlCommand("inv1.xml", xml1));
        first.IsSuccess.Should().BeTrue();
        blobStorage.Count.Should().Be(1);

        // Identical XML bytes rejected by SHA-256 idempotency
        var duplicateHash = await handler.HandleAsync(new UploadInvoiceXmlCommand("inv1-copy.xml", xml1));
        duplicateHash.IsFailure.Should().BeTrue();
        duplicateHash.Error.Code.Should().Be("Invoice.DuplicateXmlHash");
        duplicateHash.Error.Type.Should().Be(ErrorType.Conflict);

        // Distinct XML bytes sharing the same KSeF number rejected by filtered unique index check
        var xmlSameKsef = TestDataFactory.BuildKsefFa2Xml(
            invoiceNumber: "FV/2026/10/001-DUP",
            supplierNip: "9990000014",
            supplierName: "GastroHurt Sp. z o.o. - DEMO",
            issueDate: new DateOnly(2026, 10, 10),
            dueDate: new DateOnly(2026, 10, 24),
            lines: [new TestDataFactory.TestInvoiceLineInput("Filet z łososia świeży", "kg", 12m, 50.00m)],
            ksefNumber: "9990000014-20261010-AABBCCDDEEFF-01");

        var duplicateKsef = await handler.HandleAsync(new UploadInvoiceXmlCommand("inv1-ksef-dup.xml", xmlSameKsef));
        duplicateKsef.IsFailure.Should().BeTrue();
        duplicateKsef.Error.Code.Should().Be("Invoice.DuplicateKsefNumber");

        // Two distinct offline invoices WITHOUT KSeF number both succeed (filtered index WHERE KsefNumber IS NOT NULL)
        var offline1 = TestDataFactory.BuildKsefFa2Xml(
            invoiceNumber: "FV/OFFLINE/001",
            supplierNip: "9990000020",
            supplierName: "Browar i Alkohole Polskie S.A. - DEMO",
            issueDate: new DateOnly(2026, 10, 11),
            dueDate: new DateOnly(2026, 10, 25),
            lines: [new TestDataFactory.TestInvoiceLineInput("Kawa ziarnista Arabica", "kg", 5m, 70.00m, "23")],
            ksefNumber: null);

        var offline2 = TestDataFactory.BuildKsefFa2Xml(
            invoiceNumber: "FV/OFFLINE/002",
            supplierNip: "9990000020",
            supplierName: "Browar i Alkohole Polskie S.A. - DEMO",
            issueDate: new DateOnly(2026, 10, 12),
            dueDate: new DateOnly(2026, 10, 26),
            lines: [new TestDataFactory.TestInvoiceLineInput("Kawa ziarnista Arabica", "kg", 8m, 70.00m, "23")],
            ksefNumber: null);

        (await handler.HandleAsync(new UploadInvoiceXmlCommand("offline1.xml", offline1))).IsSuccess.Should().BeTrue();
        (await handler.HandleAsync(new UploadInvoiceXmlCommand("offline2.xml", offline2))).IsSuccess.Should().BeTrue();

        await using var verifyDb = _fixture.CreateDbContext();
        (await verifyDb.Invoices.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task IT_SQL_03_CategorizationRules_ShouldPersistSupplierNipAndWeightedKeywordDecisions()
    {
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero));
        await using var sp = _fixture.BuildServiceProvider(fixedTime);
        await using var scope = sp.CreateAsyncScope();

        var createRuleHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto>>();
        var uploadHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();

        // Create NIP rule for 9990000014 -> Kitchen and explicit keyword rules (clean startup has 0 rules)
        var nipRuleResult = await createRuleHandler.HandleAsync(
            new CreateCategorizationRuleCommand(RuleType.SupplierNip, "9990000014", CostCategory.KitchenId, 10));
        nipRuleResult.IsSuccess.Should().BeTrue();

        var coffeeKeywordResult = await createRuleHandler.HandleAsync(
            new CreateCategorizationRuleCommand(RuleType.ProductKeyword, "kawa", CostCategory.BarId, 20));
        coffeeKeywordResult.IsSuccess.Should().BeTrue();

        var beerKeywordResult = await createRuleHandler.HandleAsync(
            new CreateCategorizationRuleCommand(RuleType.ProductKeyword, "piwo", CostCategory.BarId, 21));
        beerKeywordResult.IsSuccess.Should().BeTrue();

        var glovesKeywordResult = await createRuleHandler.HandleAsync(
            new CreateCategorizationRuleCommand(RuleType.ProductKeyword, "rękawiczk", CostCategory.ChemicalsPackagingId, 30));
        glovesKeywordResult.IsSuccess.Should().BeTrue();

        // Invoice 1: matches NIP rule (even though line contains "Kawa")
        var xmlNip = TestDataFactory.BuildKsefFa2Xml(
            "FV/2026/NIP/01",
            "9990000014",
            "GastroHurt Sp. z o.o. - DEMO",
            new DateOnly(2026, 10, 10),
            new DateOnly(2026, 10, 24),
            [new TestDataFactory.TestInvoiceLineInput("Kawa ziarnista", "kg", 2m, 50m, "23")]);

        // Invoice 2: unmapped NIP 9990000072, keyword weighted across two lines (Chemicals 600 > Bar 100)
        var xmlWeighted = TestDataFactory.BuildKsefFa2Xml(
            "FV/2026/KW/01",
            "9990000072",
            "Hurtownia Wielobranżowa MakroMix - DEMO",
            new DateOnly(2026, 10, 11),
            new DateOnly(2026, 10, 25),
            [
                new TestDataFactory.TestInvoiceLineInput("Piwo rzemieślnicze", "szt.", 10m, 10m, "23"),
                new TestDataFactory.TestInvoiceLineInput("Rękawiczki nitrylowe L", "op.", 20m, 30m, "23")
            ]);

        var res1 = await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("nip.xml", xmlNip));
        var res2 = await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("kw.xml", xmlWeighted));

        res1.IsSuccess.Should().BeTrue();
        res1.Value.CategoryId.Should().Be(CostCategory.KitchenId);
        res1.Value.CategorizationSource.Should().Be(CategorizationSource.SupplierNipRule);

        res2.IsSuccess.Should().BeTrue();
        res2.Value.CategoryId.Should().Be(CostCategory.ChemicalsPackagingId);
        res2.Value.CategorizationSource.Should().Be(CategorizationSource.KeywordRule);

        await using var verifyDb = _fixture.CreateDbContext();
        var persisted2 = await verifyDb.Invoices.SingleAsync(x => x.Id == res2.Value.InvoiceId);
        persisted2.CategoryId.Should().Be(CostCategory.ChemicalsPackagingId);
        persisted2.CategorizationSource.Should().Be(CategorizationSource.KeywordRule);
    }
}
