using FluentAssertions;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Profitics.UnitTests.Domain;

public sealed class InvoiceTests
{
    private static readonly string ValidSha256 = new('a', 64);

    [Fact]
    public void PaymentStatus_ShouldBeUnpaidOnDueDateAndOverdueOneDayAfterUsingFakeTimeProvider()
    {
        // Arrange - UT-DOM-06
        var dueDate = new DateOnly(2026, 10, 10);
        var timeOnDueDate = new FakeTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        var todayOnDueDate = PolishTimeHelper.GetToday(timeOnDueDate);

        var invoice = CreateSampleInvoice(
            dueDate: dueDate,
            totalGross: 1000.00m,
            utcNow: timeOnDueDate.GetUtcNow().UtcDateTime,
            todayLocalDate: todayOnDueDate);

        invoice.PaymentStatus.Should().Be(PaymentStatus.Unpaid);

        // Act - Advance into 2026-10-11 Warsaw local date (22:30 UTC on Oct 10 is 00:30 CEST on Oct 11)
        timeOnDueDate.SetUtcNow(new DateTimeOffset(2026, 10, 10, 22, 30, 0, TimeSpan.Zero));
        var nextPolishDay = PolishTimeHelper.GetToday(timeOnDueDate);
        nextPolishDay.Should().Be(new DateOnly(2026, 10, 11));

        var transitioned = invoice.MarkOverdueIfExpired(nextPolishDay, timeOnDueDate.GetUtcNow().UtcDateTime);

        // Assert
        transitioned.Should().BeTrue();
        invoice.PaymentStatus.Should().Be(PaymentStatus.Overdue);
    }

    [Fact]
    public void RecordPartialPayment_WithValidInstallments_ShouldTransitionPartiallyPaidThenPaid()
    {
        // Arrange - UT-DOM-07
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 5, 9, 0, 0, TimeSpan.Zero));
        var today = PolishTimeHelper.GetToday(fakeTime);
        var invoice = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 10, 20),
            totalGross: 1000.00m,
            utcNow: fakeTime.GetUtcNow().UtcDateTime,
            todayLocalDate: today);

        // Act 1
        var firstPayment = invoice.RecordPartialPayment(400.00m, fakeTime.GetUtcNow().UtcDateTime, today);

        // Assert 1
        firstPayment.IsSuccess.Should().BeTrue();
        invoice.PaidAmount.Should().Be(400.00m);
        invoice.RemainingAmount.Should().Be(600.00m);
        invoice.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        invoice.PaidAtUtc.Should().BeNull();

        // Act 2
        fakeTime.Advance(TimeSpan.FromDays(2));
        var secondPaidAtUtc = fakeTime.GetUtcNow().UtcDateTime;
        var secondPayment = invoice.RecordPartialPayment(600.00m, secondPaidAtUtc, PolishTimeHelper.GetToday(fakeTime));

        // Assert 2
        secondPayment.IsSuccess.Should().BeTrue();
        invoice.PaidAmount.Should().Be(1000.00m);
        invoice.RemainingAmount.Should().Be(0.00m);
        invoice.PaymentStatus.Should().Be(PaymentStatus.Paid);
        invoice.PaidAtUtc.Should().Be(secondPaidAtUtc);
    }

    [Theory]
    [InlineData(500.01, "Payment.ExceedsTotalGross")]
    [InlineData(0.00, "Payment.NonPositiveAmount")]
    [InlineData(-10.00, "Payment.NonPositiveAmount")]
    public void RecordPartialPayment_WithOverpaymentOrNonPositiveAmount_ShouldFailAndPreserveState(
        decimal attemptedAmount,
        string expectedErrorCode)
    {
        // Arrange - UT-DOM-08
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 5, 9, 0, 0, TimeSpan.Zero));
        var today = PolishTimeHelper.GetToday(fakeTime);
        var invoice = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 10, 20),
            totalGross: 500.00m,
            utcNow: fakeTime.GetUtcNow().UtcDateTime,
            todayLocalDate: today);

        // Act
        var result = invoice.RecordPartialPayment(attemptedAmount, fakeTime.GetUtcNow().UtcDateTime, today);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedErrorCode);
        result.Error.Type.Should().Be(ErrorType.Validation);
        invoice.PaidAmount.Should().Be(0.00m);
        invoice.PaymentStatus.Should().Be(PaymentStatus.Unpaid);
        invoice.PaidAtUtc.Should().BeNull();
    }

    [Fact]
    public void MarkAsPaid_WhenAlreadyPaid_ShouldBeIdempotentAndPreserveOriginalPaidAtUtc()
    {
        // Arrange - UT-DOM-09
        var initialTime = new DateTime(2026, 10, 5, 10, 0, 0, DateTimeKind.Utc);
        var laterTime = new DateTime(2026, 10, 12, 15, 30, 0, DateTimeKind.Utc);
        var invoice = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 10, 20),
            totalGross: 750.00m,
            utcNow: initialTime,
            todayLocalDate: new DateOnly(2026, 10, 5));

        var firstResult = invoice.MarkAsPaid(initialTime);
        firstResult.IsSuccess.Should().BeTrue();
        invoice.PaidAtUtc.Should().Be(initialTime);

        // Act
        var secondResult = invoice.MarkAsPaid(laterTime);

        // Assert
        secondResult.IsSuccess.Should().BeTrue();
        invoice.PaymentStatus.Should().Be(PaymentStatus.Paid);
        invoice.PaidAmount.Should().Be(750.00m);
        invoice.PaidAtUtc.Should().Be(initialTime);
    }

    [Fact]
    public void AddLine_ShouldNormalizeProductNameIntoCanonicalUppercaseKey()
    {
        // Arrange - UT-DOM-10
        var utcNow = new DateTime(2026, 10, 5, 10, 0, 0, DateTimeKind.Utc);
        var invoice = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 10, 20),
            totalGross: 123.00m,
            utcNow: utcNow,
            todayLocalDate: new DateOnly(2026, 10, 5));

        // Act
        var lineResult = invoice.AddLine(
            lineNumber: 1,
            productName: "  Filet   z Łososia  Świeży ",
            unitOfMeasure: "KG",
            quantity: 2.0m,
            unitNetPrice: 50.00m,
            netAmount: 100.00m,
            vatRateCode: "23",
            vatAmount: 23.00m,
            grossAmount: 123.00m);

        // Assert
        lineResult.IsSuccess.Should().BeTrue();
        lineResult.Value.NormalizedProductName.Should().Be("FILET Z ŁOSOSIA ŚWIEŻY");
        lineResult.Value.UnitOfMeasure.Should().Be("kg");
        invoice.Lines.Should().ContainSingle();
    }

    private static Invoice CreateSampleInvoice(
        DateOnly dueDate,
        decimal totalGross,
        DateTime utcNow,
        DateOnly todayLocalDate)
    {
        var net = decimal.Round(totalGross / 1.23m, 2, MidpointRounding.AwayFromZero);
        var vat = totalGross - net;

        var result = Invoice.Create(
            rawKsefNumber: null,
            xmlSha256Hash: ValidSha256,
            rawInvoiceNumber: "FV/2026/10/001",
            rawSupplierNip: "9990000014",
            supplierName: "GastroHurt Sp. z o.o. - DEMO",
            rawBuyerNip: "9990000089",
            issueDate: new DateOnly(2026, 10, 1),
            saleDate: new DateOnly(2026, 10, 1),
            dueDate: dueDate,
            isDueDateEstimated: false,
            currency: "PLN",
            totalNet: net,
            totalVat: vat,
            totalGross: totalGross,
            isInitiallyPaid: false,
            ingestionSource: IngestionSource.ManualUpload,
            rawXmlBlobPath: "2026/10/sample.xml",
            utcNow: utcNow,
            todayLocalDate: todayLocalDate);

        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }
}
