using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Requests;
using Profitics.Application.Payments;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Payments;

public sealed class PaymentHandlersTests
{
    private static readonly DateTimeOffset FixedOffset = new(2026, 10, 15, 11, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task MarkInvoiceAsPaid_WithValidInvoiceId_ShouldMarkPaidAndSaveOnce()
    {
        // Arrange - UT-PAY-01
        var invoice = CreateSampleInvoice(dueDate: new DateOnly(2026, 10, 20), totalGross: 1230.00m);
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);

        var handler = new MarkInvoiceAsPaidCommandHandler(invoiceRepo, unitOfWork, timeProvider);

        // Act
        var result = await handler.HandleAsync(new MarkInvoiceAsPaidCommand(invoice.Id), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        invoice.PaymentStatus.Should().Be(PaymentStatus.Paid);
        invoice.PaidAmount.Should().Be(1230.00m);
        invoice.PaidAtUtc.Should().Be(FixedOffset.UtcDateTime);
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MarkInvoiceAsPaid_WhenInvoiceDoesNotExist_ShouldReturnNotFoundFailure()
    {
        // Arrange - UT-PAY-02
        var unknownId = Guid.NewGuid();
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(unknownId, Arg.Any<CancellationToken>()).Returns((Invoice?)null);

        var handler = new MarkInvoiceAsPaidCommandHandler(invoiceRepo, unitOfWork, timeProvider);

        // Act
        var result = await handler.HandleAsync(new MarkInvoiceAsPaidCommand(unknownId), CancellationToken.None);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Invoice.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecordPartialPayment_WithValidAmount_ShouldUpdateStatusAndSave()
    {
        // Arrange
        var invoice = CreateSampleInvoice(dueDate: new DateOnly(2026, 10, 20), totalGross: 1000.00m);
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);

        var handler = new RecordPartialPaymentCommandHandler(invoiceRepo, unitOfWork, timeProvider);

        // Act
        var result = await handler.HandleAsync(new RecordPartialPaymentCommand(invoice.Id, 450.00m));

        // Assert
        result.IsSuccess.Should().BeTrue();
        invoice.PaidAmount.Should().Be(450.00m);
        invoice.RemainingAmount.Should().Be(550.00m);
        invoice.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecordPartialPayment_WhenAmountExceedsRemainingGross_ShouldFailWithoutSaving()
    {
        // Arrange
        var invoice = CreateSampleInvoice(dueDate: new DateOnly(2026, 10, 20), totalGross: 500.00m);
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);

        var handler = new RecordPartialPaymentCommandHandler(invoiceRepo, unitOfWork, timeProvider);

        // Act
        var result = await handler.HandleAsync(new RecordPartialPaymentCommand(invoice.Id, 600.00m));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Payment.ExceedsTotalGross");
        result.Error.Type.Should().Be(ErrorType.Validation);
        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RefreshOverdueInvoices_ShouldTransitionExpiredInvoicesAndReturnCount()
    {
        // Arrange
        var creationTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero));
        var creationToday = PolishTimeHelper.GetToday(creationTime);

        var expiredUnpaid = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 10, 10),
            totalGross: 800m,
            utcNow: creationTime.GetUtcNow().UtcDateTime,
            todayLocalDate: creationToday);

        var expiredPartial = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 10, 12),
            totalGross: 600m,
            utcNow: creationTime.GetUtcNow().UtcDateTime,
            todayLocalDate: creationToday,
            shaChar: 'e');
        expiredPartial.RecordPartialPayment(200m, creationTime.GetUtcNow().UtcDateTime, creationToday);

        var alreadyOverdue = CreateSampleInvoice(
            dueDate: new DateOnly(2026, 9, 25),
            totalGross: 300m,
            utcNow: creationTime.GetUtcNow().UtcDateTime,
            todayLocalDate: creationToday,
            shaChar: 'f');

        var sweepTime = new FakeTimeProvider(FixedOffset);
        var sweepToday = PolishTimeHelper.GetToday(sweepTime); // 2026-10-15

        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        invoiceRepo.GetOpenInvoicesDueBeforeAsync(sweepToday, Arg.Any<CancellationToken>())
            .Returns(new[] { expiredUnpaid, expiredPartial, alreadyOverdue });

        var handler = new RefreshOverdueInvoicesCommandHandler(invoiceRepo, unitOfWork, sweepTime);

        // Act
        var result = await handler.HandleAsync(new RefreshOverdueInvoicesCommand(), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(2);
        expiredUnpaid.PaymentStatus.Should().Be(PaymentStatus.Overdue);
        expiredPartial.PaymentStatus.Should().Be(PaymentStatus.Overdue);
        alreadyOverdue.PaymentStatus.Should().Be(PaymentStatus.Overdue);
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    private static Invoice CreateSampleInvoice(
        DateOnly dueDate,
        decimal totalGross,
        DateTime? utcNow = null,
        DateOnly? todayLocalDate = null,
        char shaChar = 'd')
    {
        var net = decimal.Round(totalGross / 1.23m, 2, MidpointRounding.AwayFromZero);
        var vat = totalGross - net;

        return Invoice.Create(
            rawKsefNumber: null,
            xmlSha256Hash: new string(shaChar, 64),
            rawInvoiceNumber: "FV/2026/10/500",
            rawSupplierNip: "9990000014",
            supplierName: "GastroHurt Sp. z o.o. - DEMO",
            rawBuyerNip: "9990000089",
            issueDate: new DateOnly(2026, 10, 1),
            saleDate: null,
            dueDate: dueDate,
            isDueDateEstimated: false,
            currency: "PLN",
            totalNet: net,
            totalVat: vat,
            totalGross: totalGross,
            isInitiallyPaid: false,
            ingestionSource: IngestionSource.ManualUpload,
            rawXmlBlobPath: "2026/10/sample.xml",
            utcNow: utcNow ?? FixedOffset.UtcDateTime,
            todayLocalDate: todayLocalDate ?? new DateOnly(2026, 10, 15)).Value;
    }
}
