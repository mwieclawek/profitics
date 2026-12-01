using FluentAssertions;
using Profitics.Application.Analytics;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Analytics;

public sealed class AnalyticsQueryHandlerTests
{
    private readonly IAnalyticsReadRepository _analyticsReadRepository = Substitute.For<IAnalyticsReadRepository>();

    [Fact]
    public async Task GetMonthlyCostTrendQueryHandler_ComputesInclusiveCalendarWindowUsingPolishTimeAndDelegates()
    {
        // Arrange: 22:30 UTC on Oct 14 == 00:30 CEST on Oct 15 in Europe/Warsaw
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 14, 22, 30, 0, TimeSpan.Zero));
        var expectedPoints = new List<MonthlyCostTrendPointDto>
        {
            new(2026, 8, "2026-08", 3000m, 10000m, 30.00m, 1200m, 5000m, 24.00m),
            new(2026, 9, "2026-09", 3100m, 10000m, 31.00m, 1100m, 5000m, 22.00m),
            new(2026, 10, "2026-10", 1500m, 5000m, 30.00m, 600m, 2500m, 24.00m)
        };

        _analyticsReadRepository
            .GetMonthlyCostTrendAsync(new DateOnly(2026, 8, 1), new DateOnly(2026, 10, 15), Arg.Any<CancellationToken>())
            .Returns(expectedPoints);

        var sut = new GetMonthlyCostTrendQueryHandler(_analyticsReadRepository, fakeTime);

        // Act
        var result = await sut.HandleAsync(new GetMonthlyCostTrendQuery(Months: 3), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(expectedPoints);

        await _analyticsReadRepository.Received(1).GetMonthlyCostTrendAsync(
            new DateOnly(2026, 8, 1),
            new DateOnly(2026, 10, 15),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetMonthlyCostTrendQueryHandler_CrossYearBoundary_ComputesPreviousYearStartDate()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero));
        _analyticsReadRepository
            .GetMonthlyCostTrendAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MonthlyCostTrendPointDto>());

        var sut = new GetMonthlyCostTrendQueryHandler(_analyticsReadRepository, fakeTime);

        // Act
        var result = await sut.HandleAsync(new GetMonthlyCostTrendQuery(Months: 4), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await _analyticsReadRepository.Received(1).GetMonthlyCostTrendAsync(
            new DateOnly(2025, 11, 1),
            new DateOnly(2026, 2, 10),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetMonthlyCostTrendQueryHandler_ShouldClampMonthsAt24()
    {
        // Arrange
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero));
        var expectedDateFrom = new DateOnly(2024, 11, 1);
        var expectedDateTo = new DateOnly(2026, 10, 15);

        _analyticsReadRepository
            .GetMonthlyCostTrendAsync(expectedDateFrom, expectedDateTo, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MonthlyCostTrendPointDto>());

        var sut = new GetMonthlyCostTrendQueryHandler(_analyticsReadRepository, timeProvider);

        // Act
        var result = await sut.HandleAsync(new GetMonthlyCostTrendQuery(Months: 60), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await _analyticsReadRepository.Received(1).GetMonthlyCostTrendAsync(
            expectedDateFrom,
            expectedDateTo,
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task GetMonthlyCostTrendQueryHandler_NonPositiveMonths_ReturnsValidationFailure(int months)
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var sut = new GetMonthlyCostTrendQueryHandler(_analyticsReadRepository, fakeTime);

        // Act
        var result = await sut.HandleAsync(new GetMonthlyCostTrendQuery(Months: months), CancellationToken.None);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Analytics.InvalidMonthsCount");
        result.Error.Type.Should().Be(ErrorType.Validation);
        await _analyticsReadRepository.DidNotReceiveWithAnyArgs().GetMonthlyCostTrendAsync(default, default, default);
    }

    [Fact]
    public async Task GetPriceDriftAlertsQueryHandler_DelegatesParametersAndReturnsAlerts()
    {
        // Arrange
        var from = new DateOnly(2026, 10, 1);
        var to = new DateOnly(2026, 10, 31);
        var expected = new List<PriceDriftAlertDto>
        {
            new(
                Guid.NewGuid(),
                "FV/2026/10/01",
                "9990000014",
                "GastroHurt Sp. z o.o. - DEMO",
                new DateOnly(2026, 10, 15),
                "FV/2026/09/25",
                new DateOnly(2026, 9, 25),
                "Filet z łososia świeży",
                "kg",
                52.50m,
                55.65m,
                6.00m)
        };

        _analyticsReadRepository
            .GetPriceDriftAlertsAsync(from, to, 5.00m, Arg.Any<CancellationToken>())
            .Returns(expected);

        var sut = new GetPriceDriftAlertsQueryHandler(_analyticsReadRepository);

        // Act
        var result = await sut.HandleAsync(new GetPriceDriftAlertsQuery(from, to, 5.00m), CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(expected);
        await _analyticsReadRepository.Received(1).GetPriceDriftAlertsAsync(from, to, 5.00m, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetPriceDriftAlertsQueryHandler_NegativeThresholdOrInvertedDates_ReturnsValidationFailure()
    {
        // Arrange
        var sut = new GetPriceDriftAlertsQueryHandler(_analyticsReadRepository);

        // Act
        var invertedResult = await sut.HandleAsync(
            new GetPriceDriftAlertsQuery(new DateOnly(2026, 10, 31), new DateOnly(2026, 10, 1), 5m),
            CancellationToken.None);
        var negativeThresholdResult = await sut.HandleAsync(
            new GetPriceDriftAlertsQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), -1m),
            CancellationToken.None);

        // Assert
        invertedResult.IsFailure.Should().BeTrue();
        invertedResult.Error.Code.Should().Be("Analytics.InvalidDateRange");
        negativeThresholdResult.IsFailure.Should().BeTrue();
        negativeThresholdResult.Error.Code.Should().Be("Analytics.InvalidThreshold");
        await _analyticsReadRepository.DidNotReceiveWithAnyArgs().GetPriceDriftAlertsAsync(default, default, default, default);
    }

    [Fact]
    public async Task GetCostSummaryAndFoodBeverageCostHandlers_DelegateToRepository()
    {
        // Arrange
        var from = new DateOnly(2026, 10, 1);
        var to = new DateOnly(2026, 10, 30);

        var summaryDto = new List<CostCategorySummaryDto>
        {
            new(1, "KITCHEN", "Kuchnia", 3, 6000m, 480m, 6480m, 60.00m)
        };
        var kpiDto = new FoodBeverageCostKpiDto(
            from, to, 3100m, 10000m, 31.00m, 1200m, 5000m, 24.00m, 5300m, 100m, 1500m, 0m, 15100m, 200m, 2900m, 4300m, 1400m);

        _analyticsReadRepository.GetCostSummaryByCategoryAsync(from, to, Arg.Any<CancellationToken>()).Returns(summaryDto);
        _analyticsReadRepository.GetFoodAndBeverageCostKpisAsync(from, to, Arg.Any<CancellationToken>()).Returns(kpiDto);

        var summaryHandler = new GetCostSummaryQueryHandler(_analyticsReadRepository);
        var kpiHandler = new GetFoodBeverageCostQueryHandler(_analyticsReadRepository);

        // Act
        var summaryResult = await summaryHandler.HandleAsync(new GetCostSummaryQuery(from, to), CancellationToken.None);
        var kpiResult = await kpiHandler.HandleAsync(new GetFoodBeverageCostQuery(from, to), CancellationToken.None);
        var invalidSummaryResult = await summaryHandler.HandleAsync(new GetCostSummaryQuery(to, from), CancellationToken.None);
        var invalidKpiResult = await kpiHandler.HandleAsync(new GetFoodBeverageCostQuery(to, from), CancellationToken.None);

        // Assert
        summaryResult.IsSuccess.Should().BeTrue();
        summaryResult.Value.Should().BeEquivalentTo(summaryDto);
        kpiResult.IsSuccess.Should().BeTrue();
        kpiResult.Value.Should().Be(kpiDto);
        invalidSummaryResult.IsFailure.Should().BeTrue();
        invalidSummaryResult.Error.Code.Should().Be("Analytics.InvalidDateRange");
        invalidKpiResult.IsFailure.Should().BeTrue();
        invalidKpiResult.Error.Code.Should().Be("Analytics.InvalidDateRange");
    }
}
