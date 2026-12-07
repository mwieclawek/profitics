using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.IntegrationTests.Infrastructure;
using Xunit;

namespace Profitics.IntegrationTests.Analytics;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class ManualExpenseAndExportsIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainerFixture _fixture;

    public ManualExpenseAndExportsIntegrationTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task IT_MAN_01_ManualExpense_ShouldAppearInCostSummaryAndExportAsCsvAndPdf()
    {
        // Arrange
        var octTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));
        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString, octTime);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var attachmentBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\n%%EOF");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("ZUS-2026-10"), "InvoiceNumber");
        form.Add(new StringContent("Zakład Ubezpieczeń Społecznych"), "SupplierName");
        form.Add(new StringContent("2026-10-15"), "IssueDate");
        form.Add(new StringContent("2026-10-20"), "DueDate");
        form.Add(new StringContent("PLN"), "Currency");
        form.Add(new StringContent("1850"), "TotalNet");
        form.Add(new StringContent("1850"), "TotalGross");
        form.Add(new StringContent(CostCategory.OtherId.ToString(CultureInfo.InvariantCulture)), "CategoryId");
        form.Add(new StringContent("true"), "IsPaid");
        form.Add(new StringContent(nameof(PaymentMethod.BankTransfer)), "PaymentMethod");

        using var fileContent = new ByteArrayContent(attachmentBytes);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        form.Add(fileContent, "Attachment", "zus-potwierdzenie.pdf");

        // Act 1: Create manual expense with null NIP and BankTransfer
        var createResponse = await client.PostAsync("/api/v1/invoices/manual", form);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var created = await createResponse.Content.ReadFromJsonAsync<ImportInvoiceResultDto>();
        created.Should().NotBeNull();
        created!.InvoiceNumber.Should().Be("ZUS-2026-10");
        created.CategoryId.Should().Be(CostCategory.OtherId);
        created.PaymentStatus.Should().Be(PaymentStatus.Paid);
        created.TotalGross.Should().Be(1850.00m);

        var detail = await client.GetFromJsonAsync<InvoiceDetailDto>($"/api/v1/invoices/{created.InvoiceId}");
        detail.Should().NotBeNull();
        detail!.SupplierNip.Should().BeNull();
        detail.PaymentMethod.Should().Be(PaymentMethod.BankTransfer);
        detail.IngestionSource.Should().Be(IngestionSource.ManualExpense);
        detail.AttachmentFileName.Should().Be("zus-potwierdzenie.pdf");

        // Act 2: Verify Dapper cost summary includes the manual expense
        var summary = await client.GetFromJsonAsync<List<CostCategorySummaryDto>>(
            "/api/v1/analytics/cost-summary?dateFrom=2026-10-01&dateTo=2026-10-31");

        summary.Should().NotBeNull();
        var otherCategory = summary!.Single(x => x.CategoryCode == CostCategory.OtherCode);
        otherCategory.InvoiceCount.Should().Be(1);
        otherCategory.TotalNet.Should().Be(1850.00m);
        otherCategory.SharePercent.Should().Be(100.00m);

        // Act 3: Verify CSV export contains manual expense row
        var csvResponse = await client.GetAsync("/api/v1/invoices/export-csv?dateFrom=2026-10-01&dateTo=2026-10-31");
        csvResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        csvResponse.Content.Headers.ContentType?.MediaType.Should().Be("text/csv");

        var csvBytes = await csvResponse.Content.ReadAsByteArrayAsync();
        csvBytes.Length.Should().BeGreaterThan(3);
        csvBytes[0].Should().Be(0xEF);
        csvBytes[1].Should().Be(0xBB);
        csvBytes[2].Should().Be(0xBF);

        var csvText = Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        csvText.Should().Contain("ZUS-2026-10");
        csvText.Should().Contain("Zakład Ubezpieczeń Społecznych");
        csvText.Should().Contain("Przelew");
        csvText.Should().Contain("Koszt ręczny");

        // Act 4: Verify PDF export returns valid PDF bytes starting with %PDF-
        var pdfResponse = await client.GetAsync($"/api/v1/invoices/{created.InvoiceId}/pdf");
        pdfResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        pdfResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/pdf");

        var pdfBytes = await pdfResponse.Content.ReadAsByteArrayAsync();
        pdfBytes.Length.Should().BeGreaterThan(100);
        Encoding.ASCII.GetString(pdfBytes, 0, 5).Should().Be("%PDF-");
    }
}
