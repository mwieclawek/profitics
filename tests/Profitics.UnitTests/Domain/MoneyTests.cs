using FluentAssertions;
using Profitics.Domain.Common;
using Profitics.Domain.ValueObjects;
using Xunit;

namespace Profitics.UnitTests.Domain;

public sealed class MoneyTests
{
    [Fact]
    public void CreateAndAdd_ShouldNormalizeCurrencyAndRoundAwayFromZero()
    {
        // Arrange - UT-DOM-04
        var first = Money.Create(10.125m, "pln");
        var second = Money.Create(5.00m, "PLN");

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        first.Value.Currency.Should().Be("PLN");
        first.Value.Amount.Should().Be(10.13m);

        // Act
        var sum = first.Value.Add(second.Value);

        // Assert
        sum.IsSuccess.Should().BeTrue();
        sum.Value.Amount.Should().Be(15.13m);
        sum.Value.Currency.Should().Be("PLN");
    }

    [Fact]
    public void Create_WithNullCurrency_ShouldDefaultToPln()
    {
        var result = Money.Create(42.5m, null);

        result.IsSuccess.Should().BeTrue();
        result.Value.Currency.Should().Be("PLN");
        result.Value.Amount.Should().Be(42.50m);
    }

    [Theory]
    [InlineData("PL")]
    [InlineData("PLNN")]
    [InlineData("12A")]
    public void Create_WithInvalidCurrencyCode_ShouldReturnValidationFailure(string invalidCurrency)
    {
        var result = Money.Create(10m, invalidCurrency);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Money.InvalidCurrency");
        result.Error.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public void AddAndSubtract_WithCurrencyMismatch_ShouldReturnFailureWithoutThrowing()
    {
        // Arrange - UT-DOM-05
        var pln = Money.Create(100.00m, "PLN").Value;
        var eur = Money.Create(25.00m, "EUR").Value;

        // Act
        var addResult = pln.Add(eur);
        var subtractResult = pln.Subtract(eur);

        // Assert
        addResult.IsFailure.Should().BeTrue();
        addResult.Error.Code.Should().Be("Money.CurrencyMismatch");
        addResult.Error.Type.Should().Be(ErrorType.Validation);

        subtractResult.IsFailure.Should().BeTrue();
        subtractResult.Error.Code.Should().Be("Money.CurrencyMismatch");
        subtractResult.Error.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public void Subtract_WithMatchingCurrencies_ShouldReturnDifference()
    {
        var gross = Money.Create(100.00m, "PLN").Value;
        var paid = Money.Create(35.45m, "PLN").Value;

        var diff = gross.Subtract(paid);

        diff.IsSuccess.Should().BeTrue();
        diff.Value.Amount.Should().Be(64.55m);
    }
}
