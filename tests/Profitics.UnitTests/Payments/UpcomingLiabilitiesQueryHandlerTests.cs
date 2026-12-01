using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Payments;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Payments;

public sealed class UpcomingLiabilitiesQueryHandlerTests
{
    [Fact]
    public async Task HandleAsync_ShouldPartitionIntoOverdue7DaysAnd14DaysBucketsWithExactRemainingTotals()
    {
        // Arrange - Polish local date 2026-10-15
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var referenceDate = new DateOnly(2026, 10, 15);

        var openLiabilities = new List<LiabilityItemDto>
        {
            CreateLiability("FV/OVERDUE", new DateOnly(2026, 10, 10), 1000.00m, 250.00m, PaymentStatus.PartiallyPaid),
            CreateLiability("FV/TODAY", new DateOnly(2026, 10, 15), 300.00m, 0.00m, PaymentStatus.Unpaid),
            CreateLiability("FV/3DAYS", new DateOnly(2026, 10, 18), 500.00m, 100.00m, PaymentStatus.PartiallyPaid),
            CreateLiability("FV/7DAYS", new DateOnly(2026, 10, 22), 200.00m, 0.00m, PaymentStatus.Unpaid),
            CreateLiability("FV/10DAYS", new DateOnly(2026, 10, 25), 600.00m, 0.00m, PaymentStatus.Unpaid),
            CreateLiability("FV/14DAYS", new DateOnly(2026, 10, 29), 150.00m, 50.00m, PaymentStatus.PartiallyPaid),
            CreateLiability("FV/21DAYS", new DateOnly(2026, 11, 5), 900.00m, 0.00m, PaymentStatus.Unpaid),
            CreateLiability("FV/PAID", new DateOnly(2026, 10, 17), 400.00m, 400.00m, PaymentStatus.Paid)
        };

        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        invoiceRepo.GetOpenLiabilitiesAsync(referenceDate, Arg.Any<CancellationToken>())
            .Returns(openLiabilities);

        var handler = new GetUpcomingLiabilitiesQueryHandler(invoiceRepo, fakeTime);

        // Act
        var result = await handler.HandleAsync(new GetUpcomingLiabilitiesQuery(14), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;

        dto.ReferenceDate.Should().Be(referenceDate);

        dto.OverdueCount.Should().Be(1);
        dto.OverdueTotal.Should().Be(750.00m);
        dto.OverdueItems.Should().ContainSingle();
        dto.OverdueItems[0].InvoiceNumber.Should().Be("FV/OVERDUE");
        dto.OverdueItems[0].DaysUntilDue.Should().Be(-5);
        dto.OverdueItems[0].PaymentStatus.Should().Be(PaymentStatus.Overdue);
        dto.OverdueItems[0].RemainingAmount.Should().Be(750.00m);

        dto.DueWithin7DaysCount.Should().Be(3);
        dto.DueWithin7DaysTotal.Should().Be(900.00m);
        dto.DueWithin7DaysItems.Select(x => x.InvoiceNumber)
            .Should().Equal("FV/TODAY", "FV/3DAYS", "FV/7DAYS");
        dto.DueWithin7DaysItems.Select(x => x.DaysUntilDue)
            .Should().Equal(0, 3, 7);

        dto.DueWithin14DaysCount.Should().Be(5);
        dto.DueWithin14DaysTotal.Should().Be(1600.00m);
        dto.DueWithin14DaysItems.Select(x => x.InvoiceNumber)
            .Should().Equal("FV/TODAY", "FV/3DAYS", "FV/7DAYS", "FV/10DAYS", "FV/14DAYS");
        dto.DueWithin14DaysItems.Select(x => x.DaysUntilDue)
            .Should().Equal(0, 3, 7, 10, 14);
    }

    private static LiabilityItemDto CreateLiability(
        string invoiceNumber,
        DateOnly dueDate,
        decimal totalGross,
        decimal paidAmount,
        PaymentStatus status) =>
        new(
            Guid.NewGuid(),
            invoiceNumber,
            "GastroHurt Sp. z o.o. - DEMO",
            "9990000014",
            dueDate,
            DaysUntilDue: 0,
            totalGross,
            paidAmount,
            RemainingAmount: 0m,
            status,
            "Kuchnia");
}
