using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Sales;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Csv;

public sealed class SalesRuleHandlersTests
{
    private readonly ISalesRepository _salesRepository = Substitute.For<ISalesRepository>();
    private readonly ISalesCategoryResolver _categoryResolver = Substitute.For<ISalesCategoryResolver>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 10, 15, 8, 30, 0, TimeSpan.Zero));

    [Fact]
    public async Task UpsertSalesProductRule_WhenNewRule_ShouldAddRuleRecategorizeUnmappedAndSave()
    {
        // Arrange
        _salesRepository.FindProductRuleByMatchAsync(
                SalesRuleMatchType.ExactNormalizedName,
                "DESKA SERÓW",
                Arg.Any<CancellationToken>())
            .Returns((SalesProductRule?)null);

        _salesRepository.GetProductRulesAsync(true, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<SalesProductRule>());

        var sut = new UpsertSalesProductRuleCommandHandler(
            _salesRepository,
            _categoryResolver,
            _unitOfWork,
            _timeProvider);

        // Act
        var result = await sut.HandleAsync(new UpsertSalesProductRuleCommand(
            SalesRuleMatchType.ExactNormalizedName,
            "  Deska  serów. ",
            SalesCategory.Kitchen,
            Priority: 25));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Pattern.Should().Be("DESKA SERÓW");
        result.Value.TargetSalesCategory.Should().Be(SalesCategory.Kitchen);
        result.Value.Priority.Should().Be(25);
        result.Value.IsActive.Should().BeTrue();
        result.Value.CreatedAtUtc.Should().Be(_timeProvider.GetUtcNow().UtcDateTime);

        await _salesRepository.Received(1).AddProductRuleAsync(
            Arg.Is<SalesProductRule>(r => r.Pattern == "DESKA SERÓW"),
            Arg.Any<CancellationToken>());

        await _salesRepository.Received(1).RecategorizeUnmappedRecordsAsync(
            _categoryResolver,
            Arg.Is<IReadOnlyList<SalesProductRule>>(list => list.Any(r => r.Pattern == "DESKA SERÓW")),
            Arg.Any<CancellationToken>());

        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpsertSalesProductRule_WithUnmappedTarget_ShouldReturnValidationFailure()
    {
        // Arrange
        var sut = new UpsertSalesProductRuleCommandHandler(
            _salesRepository,
            _categoryResolver,
            _unitOfWork,
            _timeProvider);

        // Act
        var result = await sut.HandleAsync(new UpsertSalesProductRuleCommand(
            SalesRuleMatchType.KeywordContains,
            "KAWA",
            SalesCategory.Unmapped));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesProductRule.InvalidCategory");
        result.Error.Type.Should().Be(ErrorType.Validation);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task DeleteSalesProductRule_WhenMissing_ShouldReturnNotFoundFailure()
    {
        // Arrange
        var missingId = Guid.NewGuid();
        _salesRepository.GetProductRuleByIdAsync(missingId, Arg.Any<CancellationToken>())
            .Returns((SalesProductRule?)null);

        var sut = new DeleteSalesProductRuleCommandHandler(_salesRepository, _unitOfWork);

        // Act
        var result = await sut.HandleAsync(new DeleteSalesProductRuleCommand(missingId));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesCsv.RuleNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task DeleteSalesProductRule_WhenExists_ShouldRemoveAndSave()
    {
        // Arrange
        var rule = new SalesProductRule(
            Guid.NewGuid(),
            SalesRuleMatchType.KeywordContains,
            "KAWA",
            SalesCategory.Bar,
            10,
            true,
            DateTime.UtcNow);

        _salesRepository.GetProductRuleByIdAsync(rule.Id, Arg.Any<CancellationToken>())
            .Returns(rule);

        var sut = new DeleteSalesProductRuleCommandHandler(_salesRepository, _unitOfWork);

        // Act
        var result = await sut.HandleAsync(new DeleteSalesProductRuleCommand(rule.Id));

        // Assert
        result.IsSuccess.Should().BeTrue();
        _salesRepository.Received(1).RemoveProductRule(rule);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetSalesImportBatches_ShouldClampTakeAndDelegate()
    {
        // Arrange
        IReadOnlyList<SalesImportBatchDto> expected =
        [
            new SalesImportBatchDto(Guid.NewGuid(), "gopos.csv", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), 120, DateTime.UtcNow)
        ];
        _salesRepository.GetRecentBatchesAsync(200, Arg.Any<CancellationToken>()).Returns(expected);

        var sut = new GetSalesImportBatchesQueryHandler(_salesRepository);

        // Act
        var result = await sut.HandleAsync(new GetSalesImportBatchesQuery(999));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeSameAs(expected);
        await _salesRepository.Received(1).GetRecentBatchesAsync(200, Arg.Any<CancellationToken>());
    }
}
