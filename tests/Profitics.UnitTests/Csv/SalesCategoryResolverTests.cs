using FluentAssertions;
using Profitics.Application.Sales;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Xunit;

namespace Profitics.UnitTests.Csv;

public sealed class SalesCategoryResolverTests
{
    private static readonly DateTime BaseUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly SalesCategoryResolver _sut = new();

    [Fact]
    public void Resolve_WithExplicitCsvCategory_ShouldOverrideMatchingRules()
    {
        // Arrange - UT-CSV-04
        var rules = new List<SalesProductRule>
        {
            new(Guid.NewGuid(), SalesRuleMatchType.ExactNormalizedName, "KAWA Z MLEKIEM", SalesCategory.Bar, 1, true, BaseUtc)
        };

        // Act
        var resolved = _sut.Resolve("KAWA Z MLEKIEM", SalesCategory.Kitchen, rules);

        // Assert
        resolved.Should().Be(SalesCategory.Kitchen);
    }

    [Theory]
    [InlineData("Napiwek", SalesCategory.Excluded)]
    [InlineData("Opakowanie na wynos", SalesCategory.Packaging)]
    [InlineData("Kawa z mlekiem", SalesCategory.Bar)]
    [InlineData("Karafka wody.", SalesCategory.Bar)]
    [InlineData("Danie obiadowe", SalesCategory.Kitchen)]
    [InlineData("Deska serów rzemieślniczych", SalesCategory.Unmapped)]
    public void Resolve_AgainstStandardHoReCaRules_ShouldClassifyCorrectly(
        string productName,
        SalesCategory expectedCategory)
    {
        // Arrange - UT-CSV-04
        var rules = new List<SalesProductRule>
        {
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "NAPIWEK", SalesCategory.Excluded, 1, true, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "OPAKOWAN", SalesCategory.Packaging, 5, true, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "KAWA", SalesCategory.Bar, 10, true, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "WODY", SalesCategory.Bar, 15, true, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "DANIE", SalesCategory.Kitchen, 20, true, BaseUtc)
        };

        // Act
        var resolved = _sut.Resolve(productName, null, rules);

        // Assert
        resolved.Should().Be(expectedCategory);
    }

    [Fact]
    public void Resolve_ExactNormalizedNameRuleBeatsLowerPriorityKeywordRule()
    {
        // Arrange
        var rules = new List<SalesProductRule>
        {
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "KAWA", SalesCategory.Bar, 1, true, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.ExactNormalizedName, "KAWA DESEROWA TIRAMISU", SalesCategory.Kitchen, 500, true, BaseUtc)
        };

        // Act
        var resolved = _sut.Resolve("Kawa deserowa tiramisu.", null, rules);

        // Assert
        resolved.Should().Be(SalesCategory.Kitchen);
    }

    [Fact]
    public void Resolve_ShouldIgnoreInactiveRulesAndSelectLowestPriorityNumberFirst()
    {
        // Arrange
        var rules = new List<SalesProductRule>
        {
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "PIWO", SalesCategory.Excluded, 1, isActive: false, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "PIWO", SalesCategory.Kitchen, 50, isActive: true, BaseUtc),
            new(Guid.NewGuid(), SalesRuleMatchType.KeywordContains, "PIWO", SalesCategory.Bar, 10, isActive: true, BaseUtc)
        };

        // Act
        var resolved = _sut.Resolve("Piwo rzemieślnicze", null, rules);

        // Assert
        resolved.Should().Be(SalesCategory.Bar);
    }
}
