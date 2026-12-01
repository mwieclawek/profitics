using Profitics.Domain.Common;

namespace Profitics.Domain.ValueObjects;

/// <summary>
/// KSeF system reference identifier assigned upon acceptance by the Polish e-Invoice gateway.
/// </summary>
public sealed record KsefReferenceNumber
{
    public const int MaxLength = 64;

    private KsefReferenceNumber(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<KsefReferenceNumber> Create(string? rawKsefNumber)
    {
        if (string.IsNullOrWhiteSpace(rawKsefNumber))
        {
            return new Error("KsefNumber.Empty", "KSeF reference number cannot be empty.", ErrorType.Validation);
        }

        var trimmed = rawKsefNumber.Trim();
        if (trimmed.Length > MaxLength)
        {
            return new Error("KsefNumber.TooLong", $"KSeF number exceeds maximum length of {MaxLength} characters.", ErrorType.Validation);
        }

        return new KsefReferenceNumber(trimmed);
    }

    public static KsefReferenceNumber FromTrusted(string value) => new(value);

    public override string ToString() => Value;
}
