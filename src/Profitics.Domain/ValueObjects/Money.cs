using Profitics.Domain.Common;

namespace Profitics.Domain.ValueObjects;

/// <summary>
/// Monetary value rounded away from zero to 2 decimal places with explicit ISO currency code.
/// </summary>
public sealed record Money
{
    private Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public static Result<Money> Create(decimal amount, string? currency = "PLN")
    {
        var normalizedCurrency = string.IsNullOrWhiteSpace(currency)
            ? "PLN"
            : currency.Trim().ToUpperInvariant();

        if (normalizedCurrency.Length != 3 || !normalizedCurrency.All(char.IsAsciiLetter))
        {
            return new Error("Money.InvalidCurrency", $"Currency '{currency}' must be a 3-letter ISO-4217 code.", ErrorType.Validation);
        }

        var rounded = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        return new Money(rounded, normalizedCurrency);
    }

    public static Money Zero(string currency = "PLN") =>
        new(0.00m, string.IsNullOrWhiteSpace(currency) ? "PLN" : currency.Trim().ToUpperInvariant());

    public Result<Money> Add(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
        {
            return new Error(
                "Money.CurrencyMismatch",
                $"Cannot add amounts in different currencies ({Currency} vs {other.Currency}).",
                ErrorType.Validation);
        }

        return new Money(decimal.Round(Amount + other.Amount, 2, MidpointRounding.AwayFromZero), Currency);
    }

    public Result<Money> Subtract(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
        {
            return new Error(
                "Money.CurrencyMismatch",
                $"Cannot subtract amounts in different currencies ({Currency} vs {other.Currency}).",
                ErrorType.Validation);
        }

        return new Money(decimal.Round(Amount - other.Amount, 2, MidpointRounding.AwayFromZero), Currency);
    }

    public override string ToString() => $"{Amount:F2} {Currency}";
}
