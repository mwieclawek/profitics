using Profitics.Domain.Common;

namespace Profitics.Domain.ValueObjects;

/// <summary>
/// Supplier invoice document number (KSeF Fa/P_2).
/// </summary>
public sealed record InvoiceNumber
{
    public const int MaxLength = 128;

    private InvoiceNumber(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<InvoiceNumber> Create(string? rawNumber)
    {
        if (string.IsNullOrWhiteSpace(rawNumber))
        {
            return new Error("InvoiceNumber.Empty", "Invoice number (P_2) cannot be empty.", ErrorType.Validation);
        }

        var trimmed = rawNumber.Trim();
        if (trimmed.Length > MaxLength)
        {
            return new Error("InvoiceNumber.TooLong", $"Invoice number exceeds maximum length of {MaxLength} characters.", ErrorType.Validation);
        }

        return new InvoiceNumber(trimmed);
    }

    public static InvoiceNumber FromTrusted(string value) => new(value);

    public override string ToString() => Value;
}
