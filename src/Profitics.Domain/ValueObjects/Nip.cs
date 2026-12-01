using Profitics.Domain.Common;

namespace Profitics.Domain.ValueObjects;

/// <summary>
/// Polish Tax Identification Number (NIP) validated against the official modulo-11 checksum.
/// </summary>
public sealed record Nip
{
    private static readonly int[] Weights = [6, 5, 7, 2, 3, 4, 5, 6, 7];

    private Nip(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<Nip> Create(string? rawNip)
    {
        if (string.IsNullOrWhiteSpace(rawNip))
        {
            return new Error("Nip.Empty", "NIP number cannot be empty.", ErrorType.Validation);
        }

        var normalized = rawNip.Trim().ToUpperInvariant();
        if (normalized.StartsWith("PL", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        normalized = normalized.Replace("-", string.Empty, StringComparison.Ordinal)
                               .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (normalized.Length != 10 || !normalized.All(char.IsAsciiDigit))
        {
            return new Error("Nip.InvalidFormat", $"NIP '{rawNip}' must contain exactly 10 digits.", ErrorType.Validation);
        }

        var weightedSum = 0;
        for (var i = 0; i < 9; i++)
        {
            weightedSum += (normalized[i] - '0') * Weights[i];
        }

        var controlDigit = weightedSum % 11;
        if (controlDigit == 10 || controlDigit != (normalized[9] - '0'))
        {
            return new Error("Nip.InvalidChecksum", $"NIP '{normalized}' failed Polish modulo-11 checksum validation.", ErrorType.Validation);
        }

        return new Nip(normalized);
    }

    public static Nip FromTrusted(string normalizedNip) => new(normalizedNip);

    public override string ToString() => Value;
}
