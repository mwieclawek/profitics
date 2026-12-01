using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Domain.Entities;

/// <summary>
/// Individual GoPOS receipt line item normalized and keyed by (SaleDate, ReceiptNumber, NormalizedProductName).
/// </summary>
public sealed class SalesRecord : Entity<Guid>
{
    private SalesRecord() { }

    private SalesRecord(
        Guid id,
        Guid batchId,
        DateOnly saleDate,
        string receiptNumber,
        string productName,
        string normalizedProductName,
        decimal quantity,
        decimal netSales,
        decimal grossSales,
        decimal discountAmount,
        decimal grossWithoutDiscount,
        decimal posProfit,
        decimal theoreticalCost,
        SalesCategory salesCategory)
    {
        Id = id;
        BatchId = batchId;
        SaleDate = saleDate;
        ReceiptNumber = receiptNumber;
        ProductName = productName;
        NormalizedProductName = normalizedProductName;
        Quantity = quantity;
        NetSales = netSales;
        GrossSales = grossSales;
        DiscountAmount = discountAmount;
        GrossWithoutDiscount = grossWithoutDiscount;
        PosProfit = posProfit;
        TheoreticalCost = theoreticalCost;
        SalesCategory = salesCategory;
    }

    public Guid BatchId { get; private set; }

    public DateOnly SaleDate { get; private set; }

    public string ReceiptNumber { get; private set; } = string.Empty;

    public string ProductName { get; private set; } = string.Empty;

    public string NormalizedProductName { get; private set; } = string.Empty;

    /// <summary>
    /// Supports fractional POS units such as 0.5 or 1.25 (stored as decimal(10,3)).
    /// </summary>
    public decimal Quantity { get; private set; }

    public decimal NetSales { get; private set; }

    public decimal GrossSales { get; private set; }

    public decimal DiscountAmount { get; private set; }

    public decimal GrossWithoutDiscount { get; private set; }

    /// <summary>
    /// Can be negative on 100% discounted items where NetSales = 0 and TheoreticalCost &gt; 0.
    /// </summary>
    public decimal PosProfit { get; private set; }

    public decimal TheoreticalCost { get; private set; }

    public SalesCategory SalesCategory { get; private set; }

    public static Result<SalesRecord> Create(
        Guid batchId,
        DateOnly saleDate,
        string? receiptNumber,
        string? rawProductName,
        decimal quantity,
        decimal netSales,
        decimal grossSales,
        decimal discountAmount,
        decimal grossWithoutDiscount,
        decimal posProfit,
        decimal theoreticalCost,
        SalesCategory salesCategory)
    {
        var displayName = ProductNameNormalizer.NormalizeDisplay(rawProductName);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return new Error("SalesRecord.EmptyProductName", "Sales CSV row product name cannot be empty.", ErrorType.Validation);
        }

        if (displayName.Length > 256)
        {
            displayName = displayName[..256];
        }

        var normalizedKey = ProductNameNormalizer.NormalizeKey(displayName);
        if (normalizedKey.Length > 256)
        {
            normalizedKey = normalizedKey[..256];
        }

        var normalizedReceipt = string.IsNullOrWhiteSpace(receiptNumber) ? "SUMMARY" : receiptNumber.Trim();
        if (normalizedReceipt.Length > 64)
        {
            normalizedReceipt = normalizedReceipt[..64];
        }

        return new SalesRecord(
            Guid.NewGuid(),
            batchId,
            saleDate,
            normalizedReceipt,
            displayName,
            normalizedKey,
            decimal.Round(quantity, 3, MidpointRounding.AwayFromZero),
            decimal.Round(netSales, 2, MidpointRounding.AwayFromZero),
            decimal.Round(grossSales, 2, MidpointRounding.AwayFromZero),
            decimal.Round(discountAmount, 2, MidpointRounding.AwayFromZero),
            decimal.Round(grossWithoutDiscount, 2, MidpointRounding.AwayFromZero),
            decimal.Round(posProfit, 2, MidpointRounding.AwayFromZero),
            decimal.Round(theoreticalCost, 2, MidpointRounding.AwayFromZero),
            salesCategory);
    }

    public void UpdateFromImport(
        Guid batchId,
        string cleanedProductName,
        decimal quantity,
        decimal netSales,
        decimal grossSales,
        decimal discountAmount,
        decimal grossWithoutDiscount,
        decimal posProfit,
        decimal theoreticalCost,
        SalesCategory salesCategory)
    {
        BatchId = batchId;
        ProductName = cleanedProductName.Length > 256 ? cleanedProductName[..256] : cleanedProductName;
        Quantity = decimal.Round(quantity, 3, MidpointRounding.AwayFromZero);
        NetSales = decimal.Round(netSales, 2, MidpointRounding.AwayFromZero);
        GrossSales = decimal.Round(grossSales, 2, MidpointRounding.AwayFromZero);
        DiscountAmount = decimal.Round(discountAmount, 2, MidpointRounding.AwayFromZero);
        GrossWithoutDiscount = decimal.Round(grossWithoutDiscount, 2, MidpointRounding.AwayFromZero);
        PosProfit = decimal.Round(posProfit, 2, MidpointRounding.AwayFromZero);
        TheoreticalCost = decimal.Round(theoreticalCost, 2, MidpointRounding.AwayFromZero);
        SalesCategory = salesCategory;
    }

    public void ApplyCategory(SalesCategory category) => SalesCategory = category;
}
