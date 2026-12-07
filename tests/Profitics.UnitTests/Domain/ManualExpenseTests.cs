using FluentAssertions;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Xunit;

namespace Profitics.UnitTests.Domain;

public sealed class ManualExpenseTests
{
    [Fact]
    public void CreateManualExpense_WithNullNipBankTransferAndAttachment_ShouldSucceedWithManualMetadata()
    {
        // Arrange - UT-MAN-01
        var utcNow = new DateTime(2026, 10, 15, 11, 0, 0, DateTimeKind.Utc);
        var issueDate = new DateOnly(2026, 10, 15);
        var dueDate = new DateOnly(2026, 10, 20);

        // Act
        var result = Invoice.CreateManualExpense(
            rawInvoiceNumber: "ZUS-2026-10",
            rawSupplierNip: null,
            supplierName: "Zakład Ubezpieczeń Społecznych",
            issueDate: issueDate,
            dueDate: dueDate,
            currency: "pln",
            totalNet: 1850.00m,
            totalGross: 1850.00m,
            categoryId: CostCategory.OtherId,
            isPaid: true,
            paymentMethod: PaymentMethod.BankTransfer,
            attachmentBlobPath: "manual-attachments/2026/10/zus.pdf",
            attachmentFileName: "C:\\temp\\zus-potwierdzenie.pdf",
            utcNow: utcNow,
            todayLocalDate: issueDate);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var invoice = result.Value;
        invoice.InvoiceNumber.Value.Should().Be("ZUS-2026-10");
        invoice.SupplierNip.Should().BeNull();
        invoice.SupplierName.Should().Be("Zakład Ubezpieczeń Społecznych");
        invoice.Currency.Should().Be("PLN");
        invoice.TotalNet.Should().Be(1850.00m);
        invoice.TotalVat.Should().Be(0.00m);
        invoice.TotalGross.Should().Be(1850.00m);
        invoice.IngestionSource.Should().Be(IngestionSource.ManualExpense);
        invoice.CategorizationSource.Should().Be(CategorizationSource.ManualOverride);
        invoice.XmlSha256Hash.Should().BeNull();
        invoice.KsefNumber.Should().BeNull();
        invoice.RawXmlBlobPath.Should().BeNull();
        invoice.PaymentMethod.Should().Be(PaymentMethod.BankTransfer);
        invoice.PaymentStatus.Should().Be(PaymentStatus.Paid);
        invoice.PaidAmount.Should().Be(1850.00m);
        invoice.PaidAtUtc.Should().Be(utcNow);
        invoice.AttachmentBlobPath.Should().Be("manual-attachments/2026/10/zus.pdf");
        invoice.AttachmentFileName.Should().Be("zus-potwierdzenie.pdf");
    }

    [Fact]
    public void RecordPartialPaymentAndMarkAsPaid_ShouldTrackPaymentMethod()
    {
        // Arrange - UT-MAN-01 (payment method tracking)
        var utcNow = new DateTime(2026, 10, 15, 11, 0, 0, DateTimeKind.Utc);
        var today = new DateOnly(2026, 10, 15);

        var invoice = Invoice.CreateManualExpense(
            rawInvoiceNumber: "RACH/2026/10/01",
            rawSupplierNip: null,
            supplierName: "Dostawca Lokalny",
            issueDate: today,
            dueDate: today.AddDays(14),
            currency: "PLN",
            totalNet: 500.00m,
            totalGross: 615.00m,
            categoryId: CostCategory.OtherId,
            isPaid: false,
            paymentMethod: null,
            attachmentBlobPath: null,
            attachmentFileName: null,
            utcNow: utcNow,
            todayLocalDate: today).Value;

        invoice.PaymentMethod.Should().BeNull();
        invoice.PaymentStatus.Should().Be(PaymentStatus.Unpaid);

        // Act 1: partial payment with Card
        var partialResult = invoice.RecordPartialPayment(200.00m, utcNow.AddHours(1), today, PaymentMethod.Card);

        // Assert 1
        partialResult.IsSuccess.Should().BeTrue();
        invoice.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        invoice.PaymentMethod.Should().Be(PaymentMethod.Card);

        // Act 2: mark remaining as paid via BankTransfer
        var paidResult = invoice.MarkAsPaid(utcNow.AddHours(2), PaymentMethod.BankTransfer);

        // Assert 2
        paidResult.IsSuccess.Should().BeTrue();
        invoice.PaymentStatus.Should().Be(PaymentStatus.Paid);
        invoice.PaidAmount.Should().Be(615.00m);
        invoice.PaymentMethod.Should().Be(PaymentMethod.BankTransfer);
    }

    [Fact]
    public void CreateManualExpense_WithGrossLessThanNet_ShouldReturnValidationFailure()
    {
        // Arrange
        var utcNow = new DateTime(2026, 10, 15, 11, 0, 0, DateTimeKind.Utc);
        var today = new DateOnly(2026, 10, 15);

        // Act
        var result = Invoice.CreateManualExpense(
            rawInvoiceNumber: "ERR-01",
            rawSupplierNip: null,
            supplierName: "Test",
            issueDate: today,
            dueDate: today,
            currency: "PLN",
            totalNet: 200.00m,
            totalGross: 100.00m,
            categoryId: CostCategory.OtherId,
            isPaid: false,
            paymentMethod: null,
            attachmentBlobPath: null,
            attachmentFileName: null,
            utcNow: utcNow,
            todayLocalDate: today);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Invoice.InvalidAmounts");
    }
}
