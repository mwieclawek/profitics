using System.Text;
using FluentAssertions;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Exports;
using Xunit;

namespace Profitics.UnitTests.Exports;

public sealed class InvoiceExportsTests
{
    [Fact]
    public void InvoiceCsvExporter_ShouldEmitUtf8BomSemicolonDelimiterAndPolishHeaders()
    {
        // Arrange - UT-EXP-01 (CSV)
        var exporter = new InvoiceCsvExporter();
        IReadOnlyList<InvoiceSummaryDto> invoices =
        [
            new InvoiceSummaryDto(
                Guid.NewGuid(),
                "9990000014-20261010-AABBCC-01",
                "FV/2026/10/001",
                "9990000014",
                "GastroHurt Sp. z o.o.",
                new DateOnly(2026, 10, 10),
                new DateOnly(2026, 10, 24),
                IsDueDateEstimated: false,
                "PLN",
                1000.00m,
                80.00m,
                1080.00m,
                0.00m,
                1080.00m,
                PaymentStatus.Unpaid,
                CostCategory.KitchenId,
                "Kuchnia",
                CategorizationSource.SupplierNipRule,
                IngestionSource.ManualUpload,
                LineCount: 2,
                PaymentMethod: null),
            new InvoiceSummaryDto(
                Guid.NewGuid(),
                null,
                "ZUS-2026-10",
                null,
                "Zakład Ubezpieczeń Społecznych",
                new DateOnly(2026, 10, 15),
                new DateOnly(2026, 10, 20),
                IsDueDateEstimated: false,
                "PLN",
                1850.00m,
                0.00m,
                1850.00m,
                1850.00m,
                0.00m,
                PaymentStatus.Paid,
                CostCategory.OtherId,
                "Pozostałe koszty",
                CategorizationSource.ManualOverride,
                IngestionSource.ManualExpense,
                LineCount: 0,
                PaymentMethod: PaymentMethod.BankTransfer)
        ];

        // Act
        var bytes = exporter.Export(invoices);

        // Assert
        bytes.Length.Should().BeGreaterThan(3);
        bytes[0].Should().Be(0xEF);
        bytes[1].Should().Be(0xBB);
        bytes[2].Should().Be(0xBF);

        var csvText = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = csvText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(3);
        lines[0].Should().Be(
            "Numer faktury;Numer KSeF;Kontrahent;NIP;Data wystawienia;Termin płatności;Netto;VAT;Brutto;Waluta;Kategoria;Status płatności;Forma płatności;Źródło");
        lines[1].Should().Contain("FV/2026/10/001;9990000014-20261010-AABBCC-01;GastroHurt Sp. z o.o.;9990000014");
        lines[1].Should().Contain("Nieopłacona");
        lines[2].Should().Contain("ZUS-2026-10;;Zakład Ubezpieczeń Społecznych;;2026-10-15;2026-10-20;1850,00;0,00;1850,00;PLN;Pozostałe koszty;Opłacona;Przelew;Koszt ręczny");
    }

    [Fact]
    public void InvoicePdfGenerator_ShouldProduceValidPdfStartingWithMagicHeader()
    {
        // Arrange - UT-EXP-01 (PDF)
        var generator = new InvoicePdfGenerator();
        var detail = new InvoiceDetailDto(
            Guid.NewGuid(),
            KsefNumber: null,
            XmlSha256Hash: null,
            InvoiceNumber: "ZUS-2026-10",
            SupplierNip: null,
            SupplierName: "Zakład Ubezpieczeń Społecznych",
            BuyerNip: null,
            IssueDate: new DateOnly(2026, 10, 15),
            SaleDate: new DateOnly(2026, 10, 15),
            DueDate: new DateOnly(2026, 10, 20),
            IsDueDateEstimated: false,
            Currency: "PLN",
            TotalNet: 1850.00m,
            TotalVat: 0.00m,
            TotalGross: 1850.00m,
            PaidAmount: 1850.00m,
            RemainingAmount: 0.00m,
            PaidAtUtc: new DateTime(2026, 10, 15, 11, 0, 0, DateTimeKind.Utc),
            PaymentStatus: PaymentStatus.Paid,
            CategoryId: CostCategory.OtherId,
            CategoryName: "Pozostałe koszty",
            CategorizationSource: CategorizationSource.ManualOverride,
            IngestionSource: IngestionSource.ManualExpense,
            RawXmlBlobPath: null,
            ImportedAtUtc: new DateTime(2026, 10, 15, 11, 0, 0, DateTimeKind.Utc),
            Lines:
            [
                new InvoiceLineDto(
                    Guid.NewGuid(),
                    1,
                    "Składki ZUS za 10/2026",
                    "SKŁADKI ZUS ZA 10/2026",
                    "szt.",
                    1m,
                    1850.00m,
                    1850.00m,
                    "zw",
                    0.00m,
                    1850.00m)
            ],
            PaymentMethod: PaymentMethod.BankTransfer,
            AttachmentBlobPath: "manual-attachments/2026/10/zus.pdf",
            AttachmentFileName: "zus-potwierdzenie.pdf");

        // Act
        var pdfBytes = generator.Generate(detail);

        // Assert
        pdfBytes.Length.Should().BeGreaterThan(100);
        Encoding.ASCII.GetString(pdfBytes, 0, 5).Should().Be("%PDF-");
    }
}
