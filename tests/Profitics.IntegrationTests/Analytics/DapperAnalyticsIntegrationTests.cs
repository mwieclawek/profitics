using System.Text;
using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Profitics.IntegrationTests.Analytics;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class DapperAnalyticsIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainerFixture _fixture;

    public DapperAnalyticsIntegrationTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task IT_SQL_04_CostSummaryByCategory_ShouldFilterByDateAndSumSharesTo100Percent()
    {
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        await using var sp = _fixture.BuildServiceProvider(fixedTime);
        await using var scope = sp.CreateAsyncScope();

        var ruleHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto>>();
        var uploadHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var costSummaryHandler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<GetCostSummaryQuery, IReadOnlyList<CostCategorySummaryDto>>>();

        await ruleHandler.HandleAsync(new CreateCategorizationRuleCommand(RuleType.SupplierNip, "9990000014", CostCategory.KitchenId, 10));
        await ruleHandler.HandleAsync(new CreateCategorizationRuleCommand(RuleType.SupplierNip, "9990000020", CostCategory.BarId, 10));
        await ruleHandler.HandleAsync(new CreateCategorizationRuleCommand(RuleType.SupplierNip, "9990000037", CostCategory.UtilitiesId, 10));

        // Out of range (September) - must be excluded from October report
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("sep.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/SEP/01", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 9, 25), new DateOnly(2026, 10, 10),
            [new TestDataFactory.TestInvoiceLineInput("Wołowina", "kg", 100m, 99m)])));

        // October costs: 6000 Kitchen, 3000 Bar, 1000 Utilities -> 60%, 30%, 10%
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("oct1.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/OCT/01", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 19),
            [new TestDataFactory.TestInvoiceLineInput("Wołowina", "kg", 100m, 60m)])));
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("oct2.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/OCT/02", "9990000020", "Browar - DEMO", new DateOnly(2026, 10, 8), new DateOnly(2026, 10, 22),
            [new TestDataFactory.TestInvoiceLineInput("Piwo IPA", "szt.", 10m, 300m, "23")])));
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("oct3.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/OCT/03", "9990000037", "EkoEnergia - DEMO", new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 26),
            [new TestDataFactory.TestInvoiceLineInput("Energia elektryczna", "kWh", 1000m, 1m, "23")])));

        var summaryResult = await costSummaryHandler.HandleAsync(
            new GetCostSummaryQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

        summaryResult.IsSuccess.Should().BeTrue();
        var items = summaryResult.Value;

        items.First(x => x.CategoryCode == CostCategory.KitchenCode).TotalNet.Should().Be(6000.00m);
        items.First(x => x.CategoryCode == CostCategory.KitchenCode).SharePercent.Should().Be(60.00m);
        items.First(x => x.CategoryCode == CostCategory.BarCode).TotalNet.Should().Be(3000.00m);
        items.First(x => x.CategoryCode == CostCategory.BarCode).SharePercent.Should().Be(30.00m);
        items.First(x => x.CategoryCode == CostCategory.UtilitiesCode).TotalNet.Should().Be(1000.00m);
        items.First(x => x.CategoryCode == CostCategory.UtilitiesCode).SharePercent.Should().Be(10.00m);
        items.Sum(x => x.SharePercent).Should().Be(100.00m);
    }

    [Fact]
    public async Task IT_SQL_05_And_IT_SQL_06_FoodAndBeverageCost_ShouldExcludeTipsAndHandleZeroSalesSafely()
    {
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        await using var sp = _fixture.BuildServiceProvider(fixedTime);
        await using var scope = sp.CreateAsyncScope();

        var ruleHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto>>();
        var uploadHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var csvHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>>();
        var kpiHandler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto>>();

        await ruleHandler.HandleAsync(new CreateCategorizationRuleCommand(RuleType.SupplierNip, "9990000014", CostCategory.KitchenId, 10));
        await ruleHandler.HandleAsync(new CreateCategorizationRuleCommand(RuleType.SupplierNip, "9990000020", CostCategory.BarId, 10));

        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("k.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/FC/01", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 10), new DateOnly(2026, 10, 24),
            [new TestDataFactory.TestInvoiceLineInput("Filet z łososia", "kg", 100m, 31m)])));
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("b.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/FC/02", "9990000020", "Browar - DEMO", new DateOnly(2026, 10, 11), new DateOnly(2026, 10, 25),
            [new TestDataFactory.TestInvoiceLineInput("Kawa ziarnista", "kg", 20m, 60m, "23")])));

        // IT-SQL-06: Zero sales -> NULLIF avoids divide-by-zero and returns null %
        var zeroSalesKpi = await kpiHandler.HandleAsync(
            new GetFoodBeverageCostQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

        zeroSalesKpi.IsSuccess.Should().BeTrue();
        zeroSalesKpi.Value.KitchenCostsNet.Should().Be(3100.00m);
        zeroSalesKpi.Value.BarCostsNet.Should().Be(1200.00m);
        zeroSalesKpi.Value.FoodCostPercent.Should().BeNull();
        zeroSalesKpi.Value.BeverageCostPercent.Should().BeNull();

        // IT-SQL-05: Real 10-column GoPOS CSV with Tips ("Napiwek"), Packaging, Discounts & TheoreticalCost
        const string csv = """
            Data utworzenia,Numer rachunku,Produkt,"Ilość sprzedanych","Wartość sprzedaży","Wartość sprzedaży netto","Wartość zniżek","Wartość bez zniżek","Zysk","Koszt"
            "3.10.2026","00101","Danie obiadowe","200","10800","10000,00","200,00","11000","7100,00","2900,00"
            "3.10.2026","00102","Kawa z mlekiem","250","6150","5000,00","0,00","6150","4200,00","800,00"
            "4.10.2026","00103","Napiwek","10","1500","1500,00","0,00","1500","1500,00","0,00"
            "4.10.2026","00104","Opakowanie na wynos","50","123","100,00","0,00","123","60,00","40,00"
            """;

        var importSalesResult = await csvHandler.HandleAsync(
            new ImportGoPosCsvCommand("gopos-oct.csv", Encoding.UTF8.GetBytes(csv)));
        importSalesResult.IsSuccess.Should().BeTrue();

        var kpi = await kpiHandler.HandleAsync(
            new GetFoodBeverageCostQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

        kpi.IsSuccess.Should().BeTrue();
        kpi.Value.KitchenSalesNet.Should().Be(10000.00m);
        kpi.Value.FoodCostPercent.Should().Be(31.00m);      // 3100 / 10000 * 100 (Tips excluded!)
        kpi.Value.BarSalesNet.Should().Be(5000.00m);
        kpi.Value.BeverageCostPercent.Should().Be(24.00m);  // 1200 / 5000 * 100
        kpi.Value.ExcludedSalesNet.Should().Be(1500.00m);
        kpi.Value.PackagingSalesNet.Should().Be(100.00m);
        kpi.Value.TotalDiscountAmount.Should().Be(200.00m);
        kpi.Value.TotalTheoreticalPosCost.Should().Be(3740.00m);
        kpi.Value.ActualKitchenAndBarCostNet.Should().Be(4300.00m);
        kpi.Value.CostVarianceAmount.Should().Be(560.00m);
    }

    [Fact]
    public async Task IT_SQL_07_OverlappingGoPosCsvImports_ShouldUpsertByNaturalKeyWithoutDoubleCounting()
    {
        await using var sp = _fixture.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        var csvHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>>();

        const string csv1 = """
            Data utworzenia,Numer rachunku,Produkt,"Ilość sprzedanych","Wartość sprzedaży","Wartość sprzedaży netto","Wartość zniżek","Wartość bez zniżek","Zysk","Koszt"
            "3.10.2026","00101","Danie obiadowe","1","54","50,00","0,00","54","35,00","15,00"
            "4.10.2026","00102","Karafka wody.","0,5","8","6,50","0,00","8","6,50","0,00"
            """;

        // Second overlapping export corrects 4.10.2026 receipt 00102 ("Karafka wody" without trailing dot) and adds 5.10.2026
        const string csv2 = """
            Data utworzenia,Numer rachunku,Produkt,"Ilość sprzedanych","Wartość sprzedaży","Wartość sprzedaży netto","Wartość zniżek","Wartość bez zniżek","Zysk","Koszt"
            "4.10.2026","00102","Karafka wody","1,5","24","19,50","0,00","24","19,50","0,00"
            "5.10.2026","00103","Kawa z mlekiem","2","26","21,14","0,00","26","18,02","3,12"
            """;

        var r1 = await csvHandler.HandleAsync(new ImportGoPosCsvCommand("range1.csv", Encoding.UTF8.GetBytes(csv1)));
        var r2 = await csvHandler.HandleAsync(new ImportGoPosCsvCommand("range2.csv", Encoding.UTF8.GetBytes(csv2)));

        r1.IsSuccess.Should().BeTrue();
        r1.Value.InsertedCount.Should().Be(2);
        r1.Value.UpdatedCount.Should().Be(0);

        r2.IsSuccess.Should().BeTrue();
        r2.Value.InsertedCount.Should().Be(1);
        r2.Value.UpdatedCount.Should().Be(1);

        await using var db = _fixture.CreateDbContext();
        var records = await db.SalesRecords.OrderBy(r => r.SaleDate).ToListAsync();
        records.Should().HaveCount(3);

        var updatedWater = records.Single(r => r.ReceiptNumber == "00102");
        updatedWater.Quantity.Should().Be(1.500m);
        updatedWater.NetSales.Should().Be(19.50m);
        updatedWater.NormalizedProductName.Should().Be("KARAFKA WODY");
    }

    [Fact]
    public async Task IT_SQL_08_LagPriceDriftQuery_ShouldDetectCrossMonthHikesAndRespectPartitionsAnd5PercentThreshold()
    {
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        await using var sp = _fixture.BuildServiceProvider(fixedTime);
        await using var scope = sp.CreateAsyncScope();

        var uploadHandler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var alertsHandler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>>>();

        // 1) Supplier 9990000014: Salmon (kg): Sep 28 (50.00) -> Oct 05 (52.50, exact +5.00% = NO alert) -> Oct 15 (55.65, +6.00% = ALERT!)
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("s1.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/S/01", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 9, 28), new DateOnly(2026, 10, 12),
            [new TestDataFactory.TestInvoiceLineInput("Filet z łososia świeży", "kg", 10m, 50.00m)])));
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("s2.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/S/02", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 19),
            [new TestDataFactory.TestInvoiceLineInput("  Filet   z łososia  świeży ", "kg", 10m, 52.50m)])));
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("s3.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/S/03", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 15), new DateOnly(2026, 10, 29),
            [new TestDataFactory.TestInvoiceLineInput("Filet z łososia świeży.", "kg", 10m, 55.65m)])));

        // 2) Same supplier, DIFFERENT unit of measure ("op.") - must NOT compare against "kg"
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("s4.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/S/04", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 18), new DateOnly(2026, 11, 1),
            [new TestDataFactory.TestInvoiceLineInput("Filet z łososia świeży", "op.", 5m, 80.00m)])));

        // 3) DIFFERENT supplier 9990000072 for same product - must NOT compare against 9990000014
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("m1.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/M/01", "9990000072", "MakroMix - DEMO", new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 26),
            [new TestDataFactory.TestInvoiceLineInput("Filet z łososia świeży", "kg", 5m, 70.00m)])));

        // 4) Cross-month boundary alert: Supplier 9990000020 Coffee Sep 29 (60.00) -> Oct 02 (69.00, +15.00% = ALERT in Oct!)
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("b1.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/B/01", "9990000020", "Browar - DEMO", new DateOnly(2026, 9, 29), new DateOnly(2026, 10, 13),
            [new TestDataFactory.TestInvoiceLineInput("Kawa ziarnista Arabica", "kg", 5m, 60.00m, "23")])));
        await uploadHandler.HandleAsync(new UploadInvoiceXmlCommand("b2.xml", TestDataFactory.BuildKsefFa2Xml(
            "FV/B/02", "9990000020", "Browar - DEMO", new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 16),
            [new TestDataFactory.TestInvoiceLineInput("Kawa ziarnista Arabica", "kg", 5m, 69.00m, "23")])));

        var alertsResult = await alertsHandler.HandleAsync(
            new GetPriceDriftAlertsQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), 5.00m));

        alertsResult.IsSuccess.Should().BeTrue();
        alertsResult.Value.Should().HaveCount(2);

        alertsResult.Value[0].InvoiceNumber.Should().Be("FV/B/02");
        alertsResult.Value[0].PreviousInvoiceNumber.Should().Be("FV/B/01");
        alertsResult.Value[0].PriceChangePercent.Should().Be(15.00m);

        alertsResult.Value[1].InvoiceNumber.Should().Be("FV/S/03");
        alertsResult.Value[1].PreviousInvoiceNumber.Should().Be("FV/S/02");
        alertsResult.Value[1].PreviousUnitNetPrice.Should().Be(52.5000m);
        alertsResult.Value[1].CurrentUnitNetPrice.Should().Be(55.6500m);
        alertsResult.Value[1].PriceChangePercent.Should().Be(6.00m);
    }

    [Fact]
    public async Task IT_SQL_09_LiabilitiesOverdueSweepAndSearch_ShouldTransitionExpiredAndFilterByNipFormat()
    {
        var dayOfImport = new FakeTimeProvider(new DateTimeOffset(2026, 10, 5, 10, 0, 0, TimeSpan.Zero));
        await using (var spImport = _fixture.BuildServiceProvider(dayOfImport))
        {
            await using var scopeImport = spImport.CreateAsyncScope();
            var upload = scopeImport.ServiceProvider
                .GetRequiredService<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();

            // Due Oct 10 (will be overdue on Oct 15)
            await upload.HandleAsync(new UploadInvoiceXmlCommand("d1.xml", TestDataFactory.BuildKsefFa2Xml(
                "FV/DUE/01", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 10),
                [new TestDataFactory.TestInvoiceLineInput("Masło ekstra", "kg", 10m, 25m)])));
            // Due Oct 18 (+3d -> inside 7d & 14d)
            await upload.HandleAsync(new UploadInvoiceXmlCommand("d2.xml", TestDataFactory.BuildKsefFa2Xml(
                "FV/DUE/02", "9990000014", "GastroHurt - DEMO", new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 18),
                [new TestDataFactory.TestInvoiceLineInput("Oliwa", "l", 10m, 30m)])));
            // Due Oct 25 (+10d -> inside 14d only)
            await upload.HandleAsync(new UploadInvoiceXmlCommand("d3.xml", TestDataFactory.BuildKsefFa2Xml(
                "FV/DUE/03", "9990000020", "Browar - DEMO", new DateOnly(2026, 10, 3), new DateOnly(2026, 10, 25),
                [new TestDataFactory.TestInvoiceLineInput("Piwo", "szt.", 2m, 300m, "23")])));
            // Due Nov 05 (+21d -> outside 14d)
            await upload.HandleAsync(new UploadInvoiceXmlCommand("d4.xml", TestDataFactory.BuildKsefFa2Xml(
                "FV/DUE/04", "9990000037", "EkoEnergia - DEMO", new DateOnly(2026, 10, 4), new DateOnly(2026, 11, 5),
                [new TestDataFactory.TestInvoiceLineInput("Energia", "kWh", 100m, 2m, "23")])));
            // Already paid due Oct 17 -> excluded
            await upload.HandleAsync(new UploadInvoiceXmlCommand("d5.xml", TestDataFactory.BuildKsefFa2Xml(
                "FV/DUE/05", "9990000043", "Kamienica - DEMO", new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 17),
                [new TestDataFactory.TestInvoiceLineInput("Czynsz", "szt.", 1m, 5000m, "23")],
                isInitiallyPaid: true)));
        }

        // Advance clock to Oct 15 and execute OverdueInvoicesJob + query liabilities + search by formatted NIP
        var oct15Time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero));
        await using var spOct15 = _fixture.BuildServiceProvider(oct15Time);
        await using var scopeOct15 = spOct15.CreateAsyncScope();

        var overdueJob = scopeOct15.ServiceProvider.GetRequiredService<OverdueInvoicesJob>();
        await overdueJob.ExecuteAsync();

        var liabilitiesHandler = scopeOct15.ServiceProvider
            .GetRequiredService<IQueryHandler<GetUpcomingLiabilitiesQuery, UpcomingLiabilitiesDto>>();
        var liabilitiesResult = await liabilitiesHandler.HandleAsync(new GetUpcomingLiabilitiesQuery(14));

        liabilitiesResult.IsSuccess.Should().BeTrue();
        liabilitiesResult.Value.OverdueCount.Should().Be(1);
        liabilitiesResult.Value.OverdueItems.Select(x => x.InvoiceNumber).Should().Equal("FV/DUE/01");
        liabilitiesResult.Value.DueWithin7DaysCount.Should().Be(1);
        liabilitiesResult.Value.DueWithin7DaysItems.Select(x => x.InvoiceNumber).Should().Equal("FV/DUE/02");
        liabilitiesResult.Value.DueWithin14DaysCount.Should().Be(2);
        liabilitiesResult.Value.DueWithin14DaysItems.Select(x => x.InvoiceNumber).Should().BeEquivalentTo("FV/DUE/02", "FV/DUE/03");

        // Verify formatted NIP search via InvoiceRepository.GetPagedAsync (FromSqlInterpolated LIKE)
        var listHandler = scopeOct15.ServiceProvider
            .GetRequiredService<IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>>>();
        var searchResult = await listHandler.HandleAsync(new GetInvoicesListQuery(SearchTerm: "PL 999-000-0014"));

        searchResult.IsSuccess.Should().BeTrue();
        searchResult.Value.Items.Should().HaveCount(2);
        searchResult.Value.Items.Should().OnlyContain(i => i.SupplierNip == "9990000014");
    }
}
