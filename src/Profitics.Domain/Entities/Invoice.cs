using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;

namespace Profitics.Domain.Entities;

/// <summary>
/// Purchase invoice aggregate root supporting KSeF FA(2)/FA(3) metadata, payment lifecycle, and cost categorization.
/// </summary>
public sealed class Invoice : Entity<Guid>
{
    private readonly List<InvoiceLine> _lines = new();

    private Invoice() { }

    private Invoice(
        Guid id,
        KsefReferenceNumber? ksefNumber,
        string xmlSha256Hash,
        InvoiceNumber invoiceNumber,
        Nip supplierNip,
        string supplierName,
        Nip? buyerNip,
        DateOnly issueDate,
        DateOnly? saleDate,
        DateOnly dueDate,
        bool isDueDateEstimated,
        Money totalNet,
        Money totalVat,
        Money totalGross,
        decimal paidAmount,
        DateTime? paidAtUtc,
        PaymentStatus paymentStatus,
        int categoryId,
        CategorizationSource categorizationSource,
        IngestionSource ingestionSource,
        string rawXmlBlobPath,
        DateTime importedAtUtc)
    {
        Id = id;
        KsefNumber = ksefNumber;
        XmlSha256Hash = xmlSha256Hash;
        InvoiceNumber = invoiceNumber;
        SupplierNip = supplierNip;
        SupplierName = supplierName;
        BuyerNip = buyerNip;
        IssueDate = issueDate;
        SaleDate = saleDate;
        DueDate = dueDate;
        IsDueDateEstimated = isDueDateEstimated;
        Currency = totalGross.Currency;
        TotalNet = totalNet.Amount;
        TotalVat = totalVat.Amount;
        TotalGross = totalGross.Amount;
        PaidAmount = paidAmount;
        PaidAtUtc = paidAtUtc;
        PaymentStatus = paymentStatus;
        CategoryId = categoryId;
        CategorizationSource = categorizationSource;
        IngestionSource = ingestionSource;
        RawXmlBlobPath = rawXmlBlobPath;
        ImportedAtUtc = importedAtUtc;
        UpdatedAtUtc = importedAtUtc;
    }

    public KsefReferenceNumber? KsefNumber { get; private set; }

    public string XmlSha256Hash { get; private set; } = string.Empty;

    public InvoiceNumber InvoiceNumber { get; private set; } = default!;

    public Nip SupplierNip { get; private set; } = default!;

    public string SupplierName { get; private set; } = string.Empty;

    public Nip? BuyerNip { get; private set; }

    public DateOnly IssueDate { get; private set; }

    public DateOnly? SaleDate { get; private set; }

    public DateOnly DueDate { get; private set; }

    public bool IsDueDateEstimated { get; private set; }

    public string Currency { get; private set; } = "PLN";

    public decimal TotalNet { get; private set; }

    public decimal TotalVat { get; private set; }

    public decimal TotalGross { get; private set; }

    public decimal PaidAmount { get; private set; }

    public DateTime? PaidAtUtc { get; private set; }

    public PaymentStatus PaymentStatus { get; private set; }

    public int CategoryId { get; private set; }

    public CostCategory? Category { get; private set; }

    public CategorizationSource CategorizationSource { get; private set; }

    public IngestionSource IngestionSource { get; private set; }

    public string RawXmlBlobPath { get; private set; } = string.Empty;

    public DateTime ImportedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public IReadOnlyCollection<InvoiceLine> Lines => _lines.AsReadOnly();

    public decimal RemainingAmount => Math.Max(0.00m, TotalGross - PaidAmount);

    public static Result<Invoice> Create(
        string? rawKsefNumber,
        string xmlSha256Hash,
        string? rawInvoiceNumber,
        string? rawSupplierNip,
        string? supplierName,
        string? rawBuyerNip,
        DateOnly issueDate,
        DateOnly? saleDate,
        DateOnly dueDate,
        bool isDueDateEstimated,
        string? currency,
        decimal totalNet,
        decimal totalVat,
        decimal totalGross,
        bool isInitiallyPaid,
        IngestionSource ingestionSource,
        string rawXmlBlobPath,
        DateTime utcNow,
        DateOnly todayLocalDate)
    {
        if (string.IsNullOrWhiteSpace(xmlSha256Hash) || xmlSha256Hash.Length != 64)
        {
            return new Error("Invoice.InvalidHash", "XML SHA-256 hash must be a 64-character hex string.", ErrorType.Validation);
        }

        if (string.IsNullOrWhiteSpace(supplierName))
        {
            return new Error("Invoice.EmptySupplierName", "Supplier name (Podmiot1/Nazwa) cannot be empty.", ErrorType.Validation);
        }

        if (string.IsNullOrWhiteSpace(rawXmlBlobPath))
        {
            return new Error("Invoice.EmptyBlobPath", "Raw XML blob path is required.", ErrorType.Validation);
        }

        KsefReferenceNumber? ksefNumber = null;
        if (!string.IsNullOrWhiteSpace(rawKsefNumber))
        {
            var ksefResult = KsefReferenceNumber.Create(rawKsefNumber);
            if (ksefResult.IsFailure)
            {
                return ksefResult.Error;
            }

            ksefNumber = ksefResult.Value;
        }

        var invoiceNumberResult = InvoiceNumber.Create(rawInvoiceNumber);
        if (invoiceNumberResult.IsFailure)
        {
            return invoiceNumberResult.Error;
        }

        var supplierNipResult = Nip.Create(rawSupplierNip);
        if (supplierNipResult.IsFailure)
        {
            return supplierNipResult.Error;
        }

        Nip? buyerNip = null;
        if (!string.IsNullOrWhiteSpace(rawBuyerNip))
        {
            var buyerNipResult = Nip.Create(rawBuyerNip);
            if (buyerNipResult.IsSuccess)
            {
                buyerNip = buyerNipResult.Value;
            }
        }

        var netResult = Money.Create(totalNet, currency);
        if (netResult.IsFailure)
        {
            return netResult.Error;
        }

        var vatResult = Money.Create(totalVat, currency);
        if (vatResult.IsFailure)
        {
            return vatResult.Error;
        }

        var grossResult = Money.Create(totalGross, currency);
        if (grossResult.IsFailure)
        {
            return grossResult.Error;
        }

        var normalizedSupplier = supplierName.Trim();
        if (normalizedSupplier.Length > 256)
        {
            normalizedSupplier = normalizedSupplier[..256];
        }

        var initialPaidAmount = isInitiallyPaid ? grossResult.Value.Amount : 0.00m;
        DateTime? initialPaidAt = isInitiallyPaid ? utcNow : null;
        var initialStatus = ComputePaymentStatus(initialPaidAmount, grossResult.Value.Amount, dueDate, todayLocalDate);

        return new Invoice(
            Guid.NewGuid(),
            ksefNumber,
            xmlSha256Hash.ToLowerInvariant(),
            invoiceNumberResult.Value,
            supplierNipResult.Value,
            normalizedSupplier,
            buyerNip,
            issueDate,
            saleDate,
            dueDate,
            isDueDateEstimated,
            netResult.Value,
            vatResult.Value,
            grossResult.Value,
            initialPaidAmount,
            initialPaidAt,
            initialStatus,
            CostCategory.UnassignedId,
            CategorizationSource.FallbackUnassigned,
            ingestionSource,
            rawXmlBlobPath.Trim(),
            utcNow);
    }

    public Result<InvoiceLine> AddLine(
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
        var lineResult = InvoiceLine.Create(
            Id,
            lineNumber,
            productName,
            unitOfMeasure,
            quantity,
            unitNetPrice,
            netAmount,
            vatRateCode,
            vatAmount,
            grossAmount);

        if (lineResult.IsFailure)
        {
            return lineResult.Error;
        }

        _lines.Add(lineResult.Value);
        return lineResult.Value;
    }

    public void AssignCategory(int categoryId, CategorizationSource source, DateTime utcNow)
    {
        if (categoryId <= 0)
        {
            return;
        }

        CategoryId = categoryId;
        CategorizationSource = source;
        UpdatedAtUtc = utcNow;
    }

    public Result MarkAsPaid(DateTime utcNow)
    {
        if (PaymentStatus == PaymentStatus.Paid && PaidAmount >= TotalGross)
        {
            return Result.Success();
        }

        PaidAmount = TotalGross;
        PaidAtUtc ??= utcNow;
        PaymentStatus = PaymentStatus.Paid;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public Result RecordPartialPayment(decimal amount, DateTime utcNow, DateOnly todayLocalDate)
    {
        var roundedAmount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (roundedAmount <= 0.00m)
        {
            return new Error("Payment.NonPositiveAmount", "Payment amount must be greater than zero.", ErrorType.Validation);
        }

        var updatedPaid = decimal.Round(PaidAmount + roundedAmount, 2, MidpointRounding.AwayFromZero);
        if (updatedPaid > TotalGross)
        {
            return new Error(
                "Payment.ExceedsTotalGross",
                $"Total paid amount ({updatedPaid:F2}) cannot exceed invoice gross total ({TotalGross:F2}).",
                ErrorType.Validation);
        }

        PaidAmount = updatedPaid;
        if (PaidAmount >= TotalGross)
        {
            PaidAtUtc ??= utcNow;
        }

        PaymentStatus = ComputePaymentStatus(PaidAmount, TotalGross, DueDate, todayLocalDate);
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public bool MarkOverdueIfExpired(DateOnly todayLocalDate, DateTime utcNow)
    {
        var computed = ComputePaymentStatus(PaidAmount, TotalGross, DueDate, todayLocalDate);
        if (computed == PaymentStatus.Overdue && PaymentStatus != PaymentStatus.Overdue)
        {
            PaymentStatus = PaymentStatus.Overdue;
            UpdatedAtUtc = utcNow;
            return true;
        }

        return false;
    }

    public static PaymentStatus ComputePaymentStatus(
        decimal paidAmount,
        decimal totalGross,
        DateOnly dueDate,
        DateOnly todayLocalDate)
    {
        if (paidAmount >= totalGross)
        {
            return PaymentStatus.Paid;
        }

        if (dueDate < todayLocalDate)
        {
            return PaymentStatus.Overdue;
        }

        return paidAmount > 0.00m ? PaymentStatus.PartiallyPaid : PaymentStatus.Unpaid;
    }
}
