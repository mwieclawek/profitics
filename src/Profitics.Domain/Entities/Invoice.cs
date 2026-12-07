using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;

namespace Profitics.Domain.Entities;

/// <summary>
/// Purchase invoice or manual cost aggregate root supporting KSeF FA(2)/FA(3) metadata,
/// manual expenses, payment lifecycle with payment method, and cost categorization.
/// </summary>
public sealed class Invoice : Entity<Guid>
{
    private readonly List<InvoiceLine> _lines = new();

    private Invoice() { }

    private Invoice(
        Guid id,
        KsefReferenceNumber? ksefNumber,
        string? xmlSha256Hash,
        InvoiceNumber invoiceNumber,
        Nip? supplierNip,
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
        PaymentMethod? paymentMethod,
        int categoryId,
        CategorizationSource categorizationSource,
        IngestionSource ingestionSource,
        string? rawXmlBlobPath,
        string? attachmentBlobPath,
        string? attachmentFileName,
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
        PaymentMethod = paymentMethod;
        CategoryId = categoryId;
        CategorizationSource = categorizationSource;
        IngestionSource = ingestionSource;
        RawXmlBlobPath = rawXmlBlobPath;
        AttachmentBlobPath = attachmentBlobPath;
        AttachmentFileName = attachmentFileName;
        ImportedAtUtc = importedAtUtc;
        UpdatedAtUtc = importedAtUtc;
    }

    public KsefReferenceNumber? KsefNumber { get; private set; }

    public string? XmlSha256Hash { get; private set; }

    public InvoiceNumber InvoiceNumber { get; private set; } = default!;

    public Nip? SupplierNip { get; private set; }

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

    public PaymentMethod? PaymentMethod { get; private set; }

    public int CategoryId { get; private set; }

    public CostCategory? Category { get; private set; }

    public CategorizationSource CategorizationSource { get; private set; }

    public IngestionSource IngestionSource { get; private set; }

    public string? RawXmlBlobPath { get; private set; }

    public string? AttachmentBlobPath { get; private set; }

    public string? AttachmentFileName { get; private set; }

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

        var normalizedSupplier = NormalizeText(supplierName, 256);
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
            isInitiallyPaid ? Enums.PaymentMethod.Other : null,
            CostCategory.UnassignedId,
            CategorizationSource.FallbackUnassigned,
            ingestionSource,
            rawXmlBlobPath.Trim(),
            null,
            null,
            utcNow);
    }

    public static Result<Invoice> CreateManualExpense(
        string? rawInvoiceNumber,
        string? rawSupplierNip,
        string? supplierName,
        DateOnly issueDate,
        DateOnly dueDate,
        string? currency,
        decimal totalNet,
        decimal totalGross,
        int categoryId,
        bool isPaid,
        PaymentMethod? paymentMethod,
        string? attachmentBlobPath,
        string? attachmentFileName,
        DateTime utcNow,
        DateOnly todayLocalDate)
    {
        if (string.IsNullOrWhiteSpace(supplierName))
        {
            return new Error("Invoice.EmptySupplierName", "Contractor / supplier name is required.", ErrorType.Validation);
        }

        if (categoryId <= 0)
        {
            return new Error("Invoice.InvalidCategory", "Cost category must be valid.", ErrorType.Validation);
        }

        var invoiceNumberResult = InvoiceNumber.Create(rawInvoiceNumber);
        if (invoiceNumberResult.IsFailure)
        {
            return invoiceNumberResult.Error;
        }

        Nip? supplierNip = null;
        if (!string.IsNullOrWhiteSpace(rawSupplierNip))
        {
            var nipResult = Nip.Create(rawSupplierNip);
            if (nipResult.IsFailure)
            {
                return nipResult.Error;
            }

            supplierNip = nipResult.Value;
        }

        if (totalNet < 0m || totalGross < 0m || totalGross < totalNet)
        {
            return new Error(
                "Invoice.InvalidAmounts",
                "Amounts must be non-negative and gross amount cannot be less than net amount.",
                ErrorType.Validation);
        }

        var netResult = Money.Create(totalNet, currency);
        if (netResult.IsFailure)
        {
            return netResult.Error;
        }

        var grossResult = Money.Create(totalGross, currency);
        if (grossResult.IsFailure)
        {
            return grossResult.Error;
        }

        var vatResult = Money.Create(grossResult.Value.Amount - netResult.Value.Amount, currency);
        if (vatResult.IsFailure)
        {
            return vatResult.Error;
        }

        var normalizedSupplier = NormalizeText(supplierName, 256);
        var sanitizedAttachmentFileName = string.IsNullOrWhiteSpace(attachmentFileName)
            ? null
            : NormalizeText(Path.GetFileName(attachmentFileName.Trim()), 260);

        var paidAmount = isPaid ? grossResult.Value.Amount : 0.00m;
        DateTime? paidAtUtc = isPaid ? utcNow : null;
        var status = ComputePaymentStatus(paidAmount, grossResult.Value.Amount, dueDate, todayLocalDate);

        return new Invoice(
            Guid.NewGuid(),
            null,
            null,
            invoiceNumberResult.Value,
            supplierNip,
            normalizedSupplier,
            null,
            issueDate,
            issueDate,
            dueDate,
            isDueDateEstimated: false,
            netResult.Value,
            vatResult.Value,
            grossResult.Value,
            paidAmount,
            paidAtUtc,
            status,
            paymentMethod,
            categoryId,
            CategorizationSource.ManualOverride,
            IngestionSource.ManualExpense,
            null,
            string.IsNullOrWhiteSpace(attachmentBlobPath) ? null : attachmentBlobPath.Trim(),
            sanitizedAttachmentFileName,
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

    public Result MarkAsPaid(DateTime utcNow, PaymentMethod? paymentMethod = null)
    {
        if (paymentMethod.HasValue)
        {
            PaymentMethod = paymentMethod.Value;
        }

        if (PaymentStatus == PaymentStatus.Paid && PaidAmount >= TotalGross)
        {
            UpdatedAtUtc = utcNow;
            return Result.Success();
        }

        PaidAmount = TotalGross;
        PaidAtUtc ??= utcNow;
        PaymentStatus = PaymentStatus.Paid;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public Result RecordPartialPayment(decimal amount, DateTime utcNow, DateOnly todayLocalDate, PaymentMethod? paymentMethod = null)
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
        if (paymentMethod.HasValue)
        {
            PaymentMethod = paymentMethod.Value;
        }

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

    private static string NormalizeText(string raw, int maxLength)
    {
        var trimmed = raw.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
