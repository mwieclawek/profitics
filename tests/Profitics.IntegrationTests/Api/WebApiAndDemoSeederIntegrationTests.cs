using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Seeding;
using Profitics.IntegrationTests.Infrastructure;
using Profitics.Web.Api;
using Xunit;

namespace Profitics.IntegrationTests.Api;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class WebApiAndDemoSeederIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainerFixture _fixture;

    public WebApiAndDemoSeederIntegrationTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task IT_API_01_EndToEndHttpPipeline_UploadXmlCsvAnalyticsPaymentAndDashboard_ShouldSucceed()
    {
        var octTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 20, 10, 0, 0, TimeSpan.Zero));
        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, octTime);
        using var client = await factory.CreateAuthenticatedClientAsync();

        // 0. Seed keyword rule "masło" -> Kitchen (clean startup contains 0 categorization rules)
        var createRuleResponse = await client.PostAsJsonAsync(
            "/api/v1/categorization-rules",
            new CreateCategorizationRuleRequest(RuleType.ProductKeyword, "masło", CostCategory.KitchenId, 11));
        createRuleResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // 1. Upload two sequential KSeF XML invoices with +12% unit price jump
        var xml1 = TestDataFactory.BuildKsefFa2Xml(
            "FV/API/01", "9990000014", "GastroHurt Sp. z o.o. - DEMO",
            new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 16),
            [new TestDataFactory.TestInvoiceLineInput("Masło ekstra 82%", "kg", 10m, 25.00m)]);

        var xml2 = TestDataFactory.BuildKsefFa2Xml(
            "FV/API/02", "9990000014", "GastroHurt Sp. z o.o. - DEMO",
            new DateOnly(2026, 10, 15), new DateOnly(2026, 10, 29),
            [new TestDataFactory.TestInvoiceLineInput("Masło ekstra 82%", "kg", 10m, 28.00m)]);

        var res1 = await PostMultipartFileAsync(client, "/api/v1/invoices/upload-xml", "file", "api1.xml", "application/xml", xml1);
        res1.StatusCode.Should().Be(HttpStatusCode.Created);
        var imported1 = await res1.Content.ReadFromJsonAsync<ImportInvoiceResultDto>();
        imported1.Should().NotBeNull();

        // Duplicate upload returns 409 Conflict ProblemDetails
        var dupRes = await PostMultipartFileAsync(client, "/api/v1/invoices/upload-xml", "file", "api1.xml", "application/xml", xml1);
        dupRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var res2 = await PostMultipartFileAsync(client, "/api/v1/invoices/upload-xml", "file", "api2.xml", "application/xml", xml2);
        res2.StatusCode.Should().Be(HttpStatusCode.Created);
        var imported2 = await res2.Content.ReadFromJsonAsync<ImportInvoiceResultDto>();
        imported2.Should().NotBeNull();

        // 2. Upload 10-column GoPOS CSV
        const string csv = """
            Data utworzenia,Numer rachunku,Produkt,"Ilość sprzedanych","Wartość sprzedaży","Wartość sprzedaży netto","Wartość zniżek","Wartość bez zniżek","Zysk","Koszt"
            "3.10.2026","00901","Danie obiadowe","40","2160","2000,00","50,00","2210","1400,00","600,00"
            "3.10.2026","00902","Napiwek","2","50","50,00","0,00","50","50,00","0,00"
            """;
        var csvRes = await PostMultipartFileAsync(client, "/api/v1/sales/upload-csv", "file", "sales.csv", "text/csv", Encoding.UTF8.GetBytes(csv));
        csvRes.StatusCode.Should().Be(HttpStatusCode.Created);

        // 3. Query Price Drift alerts & Food Cost KPI via REST API
        var alerts = await client.GetFromJsonAsync<List<PriceDriftAlertDto>>(
            "/api/v1/analytics/price-alerts?dateFrom=2026-10-01&dateTo=2026-10-31&thresholdPercent=5");
        alerts.Should().NotBeNull();
        alerts!.Should().ContainSingle(a => a.ProductName == "Masło ekstra 82%" && a.PriceChangePercent == 12.00m);

        var foodCost = await client.GetFromJsonAsync<FoodBeverageCostKpiDto>(
            "/api/v1/analytics/food-cost?dateFrom=2026-10-01&dateTo=2026-10-31");
        foodCost.Should().NotBeNull();
        foodCost!.KitchenCostsNet.Should().Be(530.00m); // 250 + 280 from keyword "masło" -> Kuchnia
        foodCost.KitchenSalesNet.Should().Be(2000.00m);
        foodCost.FoodCostPercent.Should().Be(26.50m);
        foodCost.ExcludedSalesNet.Should().Be(50.00m);

        // 4. Mark second invoice as Paid and verify detail endpoint
        var payResponse = await client.PostAsync($"/api/v1/invoices/{imported2!.InvoiceId}/pay", content: null);
        payResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var detail = await client.GetFromJsonAsync<InvoiceDetailDto>($"/api/v1/invoices/{imported2.InvoiceId}");
        detail.Should().NotBeNull();
        detail!.PaymentStatus.Should().Be(PaymentStatus.Paid);
        detail.RemainingAmount.Should().Be(0.00m);

        // 5. Verify Swagger, HealthChecks, and Polish MVC Dashboard HTML render 200 OK
        (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);

        var dashboardResponse = await client.GetAsync("/");
        dashboardResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await dashboardResponse.Content.ReadAsStringAsync();
        html.Should().Contain("Panel Kontrolny");
        html.Should().Contain("Food Cost");
    }

    [Fact]
    public async Task IT_SEED_01_DemoDataSeeder_ShouldPopulateIdempotent3MonthDatasetWithAlertsAndKpis()
    {
        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));
        var blobStorage = new InMemoryBlobStorageService();

        await using var sp = _fixture.BuildServiceProvider(fixedTime, blobStorage, demoModeEnabled: true);
        await using var scope = sp.CreateAsyncScope();

        var baselineSeeder = scope.ServiceProvider.GetRequiredService<SystemBaselineSeeder>();
        await baselineSeeder.SeedAsync();

        var seeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
        await seeder.SeedAsync();
        // Second call must be a clean no-op
        await seeder.SeedAsync();

        await using var verifyDb = _fixture.CreateDbContext();
        var users = await verifyDb.AppUsers.ToListAsync();
        users.Should().ContainSingle(u => u.Email == SystemBaselineSeeder.DefaultAdminEmail);

        var listHandler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>>>();
        var alertsHandler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<GetPriceDriftAlertsQuery, IReadOnlyList<PriceDriftAlertDto>>>();
        var foodCostHandler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<GetFoodBeverageCostQuery, FoodBeverageCostKpiDto>>();

        var invoices = await listHandler.HandleAsync(new GetInvoicesListQuery(Page: 1, PageSize: 50));
        invoices.IsSuccess.Should().BeTrue();
        invoices.Value.TotalCount.Should().Be(19);
        invoices.Value.Items.Select(x => x.PaymentStatus).Should().Contain(
        [
            PaymentStatus.Paid,
            PaymentStatus.PartiallyPaid,
            PaymentStatus.Overdue,
            PaymentStatus.Unpaid
        ]);

        var alerts = await alertsHandler.HandleAsync(
            new GetPriceDriftAlertsQuery(new DateOnly(2026, 8, 1), new DateOnly(2026, 11, 30), 5.00m));
        alerts.IsSuccess.Should().BeTrue();
        alerts.Value.Count.Should().BeGreaterThanOrEqualTo(4);

        var kpi = await foodCostHandler.HandleAsync(
            new GetFoodBeverageCostQuery(new DateOnly(2026, 10, 17), new DateOnly(2026, 11, 15)));
        kpi.IsSuccess.Should().BeTrue();
        kpi.Value.FoodCostPercent.Should().NotBeNull();
        kpi.Value.BeverageCostPercent.Should().NotBeNull();
        kpi.Value.ExcludedSalesNet.Should().BeGreaterThan(0m);
        kpi.Value.TotalDiscountAmount.Should().BeGreaterThan(0m);
    }

    private static async Task<HttpResponseMessage> PostMultipartFileAsync(
        HttpClient client,
        string url,
        string fieldName,
        string fileName,
        string contentType,
        byte[] content)
    {
        using var multipart = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        multipart.Add(fileContent, fieldName, fileName);
        return await client.PostAsync(url, multipart);
    }
}
