using Profitics.Domain.Common;

namespace Profitics.Domain.Entities;

/// <summary>
/// Single line item extracted from a KSeF XML invoice (Fa/FaWiersz).
/// </summary>
public sealed class InvoiceLine : Entity<Guid>
{
    private InvoiceLine() { }

    internal InvoiceLine(
        Guid id,
        Guid invoiceId,
        int lineNumber,
        string productName,
        string normalizedProductName,
        string unitOfMeasure,
        decimal quantity,
        decimal unitNetPrice,
        decimal netAmount,
        string vatRateCode,
        decimal vatAmount,
        decimal grossAmount)
    {
        Id = id;
        InvoiceId = invoiceId;
        LineNumber = lineNumber;
        ProductName = productName;
        NormalizedProductName = normalizedProductName;
        UnitOfMeasure = unitOfMeasure;
        Quantity = quantity;
        UnitNetPrice = unitNetPrice;
        NetAmount = netAmount;
        VatRateCode = vatRateCode;
        VatAmount = vatAmount;
        GrossAmount = grossAmount;
    }

    public Guid InvoiceId { get; private set; }

    public int LineNumber { get; private set; }

    public string ProductName { get; private set; } = string.Empty;

    public string NormalizedProductName { get; private set; } = string.Empty;

    public string UnitOfMeasure { get; private set; } = string.Empty;

    public decimal Quantity { get; private set; }

    public decimal UnitNetPrice { get; private set; }

    public decimal NetAmount { get; private set; }

    public string VatRateCode { get; private set; } = string.Empty;

    public decimal VatAmount { get; private set; }

    public decimal GrossAmount { get; private set; }

    internal static Result<InvoiceLine> Create(
        Guid invoiceId,
        int lineNumber,
        string? productName,
        string? unitOfMeasure,
        decimal quantity,
        decimal unitNetPrice,
        decimal netAmount,
        string? vatRateCode,
        decimal vatAmount,
        decimal grossAmount)
    {
        if (string.IsNullOrWhiteSpace(productName))
        {
            return new Error("InvoiceLine.EmptyProductName", $"Line {lineNumber}: product name (P_7) cannot be empty.", ErrorType.Validation);
        }

        var cleanedDisplay = productName.Trim();
        if (cleanedDisplay.Length > 512)
        {
            cleanedDisplay = cleanedDisplay[..512];
        }

        var normalizedKey = ProductNameNormalizer.NormalizeKey(cleanedDisplay);
        if (normalizedKey.Length > 512)
        {
            normalizedKey = normalizedKey[..512];
        }

        var normalizedUnit = string.IsNullOrWhiteSpace(unitOfMeasure)
            ? "szt."
            : unitOfMeasure.Trim().ToLowerInvariant();
        if (normalizedUnit.Length > 32)
        {
            normalizedUnit = normalizedUnit[..32];
        }

        var normalizedVat = string.IsNullOrWhiteSpace(vatRateCode)
            ? "23"
            : vatRateCode.Trim().ToLowerInvariant();
        if (normalizedVat.Length > 10)
        {
            normalizedVat = normalizedVat[..10];
        }

        return new InvoiceLine(
            Guid.NewGuid(),
            invoiceId,
            lineNumber > 0 ? lineNumber : 1,
            cleanedDisplay,
            normalizedKey,
            normalizedUnit,
            decimal.Round(quantity, 4, MidpointRounding.AwayFromZero),
            decimal.Round(unitNetPrice, 4, MidpointRounding.AwayFromZero),
            decimal.Round(netAmount, 2, MidpointRounding.AwayFromZero),
            normalizedVat,
            decimal.Round(vatAmount, 2, MidpointRounding.AwayFromZero),
            decimal.Round(grossAmount, 2, MidpointRounding.AwayFromZero));
    }
}
