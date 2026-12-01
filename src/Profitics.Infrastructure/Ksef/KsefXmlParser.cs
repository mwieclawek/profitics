using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.ValueObjects;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Hardened KSeF XML invoice parser supporting both FA(2) and FA(3) schemas via LocalName traversal.
/// </summary>
public sealed partial class KsefXmlParser : IKsefXmlParser
{
    public const int MaxXmlSizeBytes = 5 * 1024 * 1024;
    public const string Fa2Namespace = "http://crd.gov.pl/wzor/2023/06/29/12648/";
    public const string Fa3Namespace = "http://crd.gov.pl/wzor/2025/06/25/13775/";

    private static readonly string[] NetBucketElementNames =
    [
        "P_13_1", "P_13_2", "P_13_3", "P_13_4", "P_13_5",
        "P_13_6", "P_13_6_1", "P_13_6_2", "P_13_6_3", "P_13_7"
    ];

    private static readonly string[] VatBucketElementNames =
    [
        "P_14_1", "P_14_2", "P_14_3", "P_14_4", "P_14_5"
    ];

    [GeneratedRegex(@"\d+", RegexOptions.Compiled)]
    private static partial Regex IntegerRegex();

    public Result<ParsedInvoiceDto> Parse(byte[] xmlBytes, string? explicitKsefNumber = null)
    {
        if (xmlBytes is null || xmlBytes.Length == 0)
        {
            return DomainErrors.Invoice.EmptyFile;
        }

        if (xmlBytes.Length > MaxXmlSizeBytes)
        {
            return DomainErrors.Invoice.FileTooLarge(MaxXmlSizeBytes);
        }

        var sha256Hash = Convert.ToHexString(SHA256.HashData(xmlBytes)).ToLowerInvariant();

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = 10_000_000,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            };

            using var stream = new MemoryStream(xmlBytes, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            if (IsSecurityViolation(ex))
            {
                return DomainErrors.KsefXml.SecurityViolation(ex.Message);
            }

            return DomainErrors.KsefXml.InvalidStructure(ex.Message);
        }
        catch (DecoderFallbackException ex)
        {
            return DomainErrors.KsefXml.InvalidStructure($"Invalid XML character encoding: {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            return DomainErrors.KsefXml.InvalidStructure(ex.Message);
        }

        var root = document.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "Faktura", StringComparison.Ordinal))
        {
            return DomainErrors.KsefXml.InvalidStructure("Root XML element must be 'Faktura'.");
        }

        var naglowek = FindElement(root, "Naglowek");
        var schemaResult = ResolveSchemaVersion(root, naglowek);
        if (schemaResult.IsFailure)
        {
            return schemaResult.Error;
        }

        var schemaVersion = schemaResult.Value;

        string? ksefNumber = null;
        var rawKsefNumber = !string.IsNullOrWhiteSpace(explicitKsefNumber)
            ? explicitKsefNumber.Trim()
            : GetElementValue(naglowek, "NumerKSeF");
        if (!string.IsNullOrWhiteSpace(rawKsefNumber))
        {
            var ksefResult = KsefReferenceNumber.Create(rawKsefNumber);
            if (ksefResult.IsFailure)
            {
                return DomainErrors.KsefXml.InvalidStructure(ksefResult.Error.Message);
            }

            ksefNumber = ksefResult.Value.Value;
        }

        var podmiot1 = FindElement(root, "Podmiot1");
        var podmiot1Data = FindElement(podmiot1, "DaneIdentyfikacyjne");
        if (podmiot1 is null || podmiot1Data is null)
        {
            return DomainErrors.KsefXml.InvalidStructure("Missing required supplier section 'Podmiot1/DaneIdentyfikacyjne'.");
        }

        var supplierNipResult = Nip.Create(GetElementValue(podmiot1Data, "NIP"));
        if (supplierNipResult.IsFailure)
        {
            return DomainErrors.KsefXml.InvalidStructure($"Invalid supplier NIP: {supplierNipResult.Error.Message}");
        }

        var rawSupplierName = FirstNonEmpty(
            GetElementValue(podmiot1Data, "Nazwa"),
            GetElementValue(podmiot1Data, "PelnaNazwa"));
        if (string.IsNullOrWhiteSpace(rawSupplierName))
        {
            return DomainErrors.KsefXml.InvalidStructure("Missing supplier name (Podmiot1/DaneIdentyfikacyjne/Nazwa).");
        }

        var supplierName = rawSupplierName.Length > 256 ? rawSupplierName[..256] : rawSupplierName;

        string? buyerNip = null;
        var podmiot2 = FindElement(root, "Podmiot2");
        var podmiot2Data = FindElement(podmiot2, "DaneIdentyfikacyjne");
        if (podmiot2Data is not null)
        {
            var brakId = GetElementValue(podmiot2Data, "BrakID");
            if (!string.Equals(brakId, "1", StringComparison.Ordinal)
                && !string.Equals(brakId, "true", StringComparison.OrdinalIgnoreCase))
            {
                var rawBuyerNip = GetElementValue(podmiot2Data, "NIP");
                if (!string.IsNullOrWhiteSpace(rawBuyerNip))
                {
                    var buyerNipResult = Nip.Create(rawBuyerNip);
                    if (buyerNipResult.IsSuccess)
                    {
                        buyerNip = buyerNipResult.Value.Value;
                    }
                }
            }
        }

        var fa = FindElement(root, "Fa");
        if (fa is null)
        {
            return DomainErrors.KsefXml.InvalidStructure("Missing required invoice body element 'Fa'.");
        }

        var rawCurrency = GetElementValue(fa, "KodWaluty");
        var currency = string.IsNullOrWhiteSpace(rawCurrency) ? "PLN" : rawCurrency.ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
        {
            return DomainErrors.KsefXml.InvalidStructure($"Invalid ISO currency code '{currency}' in Fa/KodWaluty.");
        }

        var rawIssueDate = GetElementValue(fa, "P_1");
        if (!TryParseIsoDate(rawIssueDate, out var issueDate))
        {
            return DomainErrors.KsefXml.InvalidStructure("Missing or invalid issue date (Fa/P_1).");
        }

        var invoiceNumberResult = InvoiceNumber.Create(GetElementValue(fa, "P_2"));
        if (invoiceNumberResult.IsFailure)
        {
            return DomainErrors.KsefXml.InvalidStructure(invoiceNumberResult.Error.Message);
        }

        DateOnly? saleDate = null;
        var rawSaleDate = FirstNonEmpty(
            GetElementValue(fa, "P_6"),
            GetElementValue(FindElement(fa, "OkresFa"), "P_6_Do"));
        if (!string.IsNullOrWhiteSpace(rawSaleDate))
        {
            if (!TryParseIsoDate(rawSaleDate, out var parsedSaleDate))
            {
                return DomainErrors.KsefXml.InvalidStructure($"Invalid sale date '{rawSaleDate}' in Fa/P_6.");
            }

            saleDate = parsedSaleDate;
        }

        var (dueDate, isDueDateEstimated, isInitiallyPaid) = ResolvePaymentTerms(fa, issueDate);

        var linesResult = ParseLines(fa);
        if (linesResult.IsFailure)
        {
            return linesResult.Error;
        }

        var lines = linesResult.Value;

        var rawGrossTotal = GetElementValue(fa, "P_15");
        if (!TryParseDecimal(rawGrossTotal, out var parsedTotalGross))
        {
            return DomainErrors.KsefXml.InvalidStructure("Missing or invalid gross payable total (Fa/P_15).");
        }

        var totalGross = decimal.Round(parsedTotalGross, 2, MidpointRounding.AwayFromZero);

        var netBucketsResult = SumMatchingElements(fa, NetBucketElementNames);
        if (netBucketsResult.IsFailure)
        {
            return netBucketsResult.Error;
        }

        var totalNet = netBucketsResult.Value.HasAny
            ? decimal.Round(netBucketsResult.Value.Sum, 2, MidpointRounding.AwayFromZero)
            : decimal.Round(lines.Sum(x => x.NetAmount), 2, MidpointRounding.AwayFromZero);

        var vatBucketsResult = SumMatchingElements(fa, VatBucketElementNames);
        if (vatBucketsResult.IsFailure)
        {
            return vatBucketsResult.Error;
        }

        var totalVat = vatBucketsResult.Value.HasAny
            ? decimal.Round(vatBucketsResult.Value.Sum, 2, MidpointRounding.AwayFromZero)
            : decimal.Round(totalGross - totalNet, 2, MidpointRounding.AwayFromZero);

        return new ParsedInvoiceDto(
            schemaVersion,
            ksefNumber,
            sha256Hash,
            invoiceNumberResult.Value.Value,
            supplierNipResult.Value.Value,
            supplierName,
            buyerNip,
            issueDate,
            saleDate,
            dueDate,
            isDueDateEstimated,
            currency,
            totalNet,
            totalVat,
            totalGross,
            isInitiallyPaid,
            lines);
    }

    private static Result<string> ResolveSchemaVersion(XElement root, XElement? naglowek)
    {
        var rootNamespace = root.Name.NamespaceName;
        var hasKnownNamespace = string.Equals(rootNamespace, Fa2Namespace, StringComparison.Ordinal)
            || string.Equals(rootNamespace, Fa3Namespace, StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(rootNamespace) && !hasKnownNamespace)
        {
            return DomainErrors.KsefXml.UnsupportedSchema(rootNamespace);
        }

        var kodFormularza = FindElement(naglowek, "KodFormularza");
        var kodSystemowy = kodFormularza?.Attribute("kodSystemowy")?.Value?.Trim();

        if (!string.IsNullOrWhiteSpace(kodSystemowy))
        {
            if (string.Equals(kodSystemowy, "FA (2)", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kodSystemowy, "FA(2)", StringComparison.OrdinalIgnoreCase))
            {
                return "FA (2)";
            }

            if (string.Equals(kodSystemowy, "FA (3)", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kodSystemowy, "FA(3)", StringComparison.OrdinalIgnoreCase))
            {
                return "FA (3)";
            }

            return DomainErrors.KsefXml.UnsupportedSchema(kodSystemowy);
        }

        if (string.Equals(rootNamespace, Fa2Namespace, StringComparison.Ordinal))
        {
            return "FA (2)";
        }

        if (string.Equals(rootNamespace, Fa3Namespace, StringComparison.Ordinal))
        {
            return "FA (3)";
        }

        return DomainErrors.KsefXml.UnsupportedSchema(null);
    }

    private static (DateOnly DueDate, bool IsEstimated, bool IsInitiallyPaid) ResolvePaymentTerms(
        XElement fa,
        DateOnly issueDate)
    {
        var platnosc = FindElement(fa, "Platnosc");
        if (platnosc is null)
        {
            return (issueDate.AddDays(14), true, false);
        }

        var zaplaconoRaw = GetElementValue(platnosc, "Zaplacono");
        var isInitiallyPaid = string.Equals(zaplaconoRaw, "1", StringComparison.Ordinal)
            || string.Equals(zaplaconoRaw, "true", StringComparison.OrdinalIgnoreCase);

        var terminElements = FindElements(platnosc, "TerminPlatnosci").ToList();

        // Priority 1: Explicit payment due date element (TerminPlatnosci/Termin).
        foreach (var terminElement in terminElements)
        {
            var rawDueDate = GetElementValue(terminElement, "Termin");
            if (TryParseIsoDate(rawDueDate, out var explicitDueDate))
            {
                return (explicitDueDate, false, isInitiallyPaid);
            }
        }

        // Priority 2: Term description containing day count (TerminPlatnosci/TerminOpis).
        foreach (var terminElement in terminElements)
        {
            var terminOpis = FindElement(terminElement, "TerminOpis");
            if (terminOpis is null)
            {
                continue;
            }

            var iloscText = GetElementValue(terminOpis, "Ilosc");
            var sourceText = !string.IsNullOrWhiteSpace(iloscText)
                ? iloscText
                : terminOpis.Value.Trim();

            var match = IntegerRegex().Match(sourceText);
            if (match.Success
                && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                && days >= 0
                && days <= 3650)
            {
                return (issueDate.AddDays(days), false, isInitiallyPaid);
            }
        }

        // Priority 3: Pre-paid flag (Zaplacono == 1/true) -> DataZaplaty or IssueDate.
        if (isInitiallyPaid)
        {
            var rawPaidDate = GetElementValue(platnosc, "DataZaplaty");
            var resolvedPaidDate = TryParseIsoDate(rawPaidDate, out var paidDate)
                ? paidDate
                : issueDate;
            return (resolvedPaidDate, false, true);
        }

        // Priority 4: Fallback 14-day payment term flagged as estimated.
        return (issueDate.AddDays(14), true, false);
    }

    private static Result<IReadOnlyList<ParsedInvoiceLineDto>> ParseLines(XElement fa)
    {
        var lineElements = FindElements(fa, "FaWiersz").ToList();
        var lines = new List<ParsedInvoiceLineDto>(lineElements.Count);

        for (var index = 0; index < lineElements.Count; index++)
        {
            var lineElement = lineElements[index];

            var rawLineNumber = GetElementValue(lineElement, "NrWierszaFa");
            var lineNumber = int.TryParse(rawLineNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLineNo)
                && parsedLineNo > 0
                ? parsedLineNo
                : index + 1;

            var rawProductName = GetElementValue(lineElement, "P_7");
            if (string.IsNullOrWhiteSpace(rawProductName))
            {
                return DomainErrors.KsefXml.InvalidStructure($"Line {lineNumber}: missing product name (FaWiersz/P_7).");
            }

            var productName = rawProductName.Length > 512 ? rawProductName[..512] : rawProductName;

            var rawUnit = GetElementValue(lineElement, "P_8A");
            var unitOfMeasure = string.IsNullOrWhiteSpace(rawUnit)
                ? "szt."
                : rawUnit.ToLowerInvariant();
            if (unitOfMeasure.Length > 32)
            {
                unitOfMeasure = unitOfMeasure[..32];
            }

            var quantity = 1m;
            var rawQuantity = GetElementValue(lineElement, "P_8B");
            if (!string.IsNullOrWhiteSpace(rawQuantity))
            {
                if (!TryParseDecimal(rawQuantity, out var parsedQuantity))
                {
                    return DomainErrors.KsefXml.InvalidStructure($"Line {lineNumber}: invalid quantity '{rawQuantity}' in P_8B.");
                }

                quantity = decimal.Round(parsedQuantity, 4, MidpointRounding.AwayFromZero);
            }

            var rawVatCode = GetElementValue(lineElement, "P_12");
            var vatRateCode = string.IsNullOrWhiteSpace(rawVatCode)
                ? "23"
                : rawVatCode.ToLowerInvariant();
            if (vatRateCode.Length > 10)
            {
                vatRateCode = vatRateCode[..10];
            }

            var numericVatRate = ResolveNumericVatRate(vatRateCode);

            decimal? p9A = null;
            var rawP9A = GetElementValue(lineElement, "P_9A");
            if (!string.IsNullOrWhiteSpace(rawP9A))
            {
                if (!TryParseDecimal(rawP9A, out var parsedP9A))
                {
                    return DomainErrors.KsefXml.InvalidStructure($"Line {lineNumber}: invalid unit net price '{rawP9A}' in P_9A.");
                }

                p9A = parsedP9A;
            }

            decimal? p9B = null;
            var rawP9B = GetElementValue(lineElement, "P_9B");
            if (!string.IsNullOrWhiteSpace(rawP9B))
            {
                if (!TryParseDecimal(rawP9B, out var parsedP9B))
                {
                    return DomainErrors.KsefXml.InvalidStructure($"Line {lineNumber}: invalid unit gross price '{rawP9B}' in P_9B.");
                }

                p9B = parsedP9B;
            }

            decimal? p11 = null;
            var rawP11 = GetElementValue(lineElement, "P_11");
            if (!string.IsNullOrWhiteSpace(rawP11))
            {
                if (!TryParseDecimal(rawP11, out var parsedP11))
                {
                    return DomainErrors.KsefXml.InvalidStructure($"Line {lineNumber}: invalid net amount '{rawP11}' in P_11.");
                }

                p11 = parsedP11;
            }

            decimal? p11A = null;
            var rawP11A = GetElementValue(lineElement, "P_11A");
            if (!string.IsNullOrWhiteSpace(rawP11A))
            {
                if (!TryParseDecimal(rawP11A, out var parsedP11A))
                {
                    return DomainErrors.KsefXml.InvalidStructure($"Line {lineNumber}: invalid gross amount '{rawP11A}' in P_11A.");
                }

                p11A = parsedP11A;
            }

            decimal netAmount;
            if (p11.HasValue)
            {
                netAmount = decimal.Round(p11.Value, 2, MidpointRounding.AwayFromZero);
            }
            else if (p11A.HasValue)
            {
                netAmount = decimal.Round(p11A.Value / (1m + numericVatRate), 2, MidpointRounding.AwayFromZero);
            }
            else if (p9A.HasValue)
            {
                netAmount = decimal.Round(p9A.Value * quantity, 2, MidpointRounding.AwayFromZero);
            }
            else if (p9B.HasValue)
            {
                var derivedUnitNet = decimal.Round(p9B.Value / (1m + numericVatRate), 4, MidpointRounding.AwayFromZero);
                netAmount = decimal.Round(derivedUnitNet * quantity, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                netAmount = 0.00m;
            }

            decimal unitNetPrice;
            if (p9A.HasValue)
            {
                unitNetPrice = decimal.Round(p9A.Value, 4, MidpointRounding.AwayFromZero);
            }
            else if (p9B.HasValue)
            {
                unitNetPrice = decimal.Round(p9B.Value / (1m + numericVatRate), 4, MidpointRounding.AwayFromZero);
            }
            else if (quantity != 0m)
            {
                unitNetPrice = decimal.Round(netAmount / quantity, 4, MidpointRounding.AwayFromZero);
            }
            else
            {
                unitNetPrice = 0.0000m;
            }

            var vatAmount = decimal.Round(netAmount * numericVatRate, 2, MidpointRounding.AwayFromZero);
            var grossAmount = p11A.HasValue
                ? decimal.Round(p11A.Value, 2, MidpointRounding.AwayFromZero)
                : decimal.Round(netAmount + vatAmount, 2, MidpointRounding.AwayFromZero);

            lines.Add(new ParsedInvoiceLineDto(
                lineNumber,
                productName,
                unitOfMeasure,
                quantity,
                unitNetPrice,
                netAmount,
                vatRateCode,
                vatAmount,
                grossAmount));
        }

        return lines;
    }

    private static Result<(decimal Sum, bool HasAny)> SumMatchingElements(
        XElement parent,
        IReadOnlyList<string> elementNames)
    {
        var sum = 0.00m;
        var hasAny = false;

        foreach (var name in elementNames)
        {
            var rawValue = GetElementValue(parent, name);
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                continue;
            }

            if (!TryParseDecimal(rawValue, out var parsed))
            {
                return DomainErrors.KsefXml.InvalidStructure($"Invalid monetary value '{rawValue}' in element '{name}'.");
            }

            sum += parsed;
            hasAny = true;
        }

        return (sum, hasAny);
    }

    private static decimal ResolveNumericVatRate(string vatRateCode)
    {
        switch (vatRateCode)
        {
            case "23":
                return 0.23m;
            case "22":
                return 0.22m;
            case "8":
                return 0.08m;
            case "7":
                return 0.07m;
            case "5":
                return 0.05m;
            case "4":
                return 0.04m;
            case "3":
                return 0.03m;
            case "0":
            case "0 kr":
            case "0 wdt":
            case "0 ex":
            case "zw":
            case "np":
            case "np i":
            case "np ii":
            case "oo":
                return 0.00m;
            default:
                var trimmed = vatRateCode.TrimEnd('%', ' ');
                if (TryParseDecimal(trimmed, out var numericRate) && numericRate >= 0m && numericRate <= 100m)
                {
                    return numericRate / 100m;
                }

                return 0.00m;
        }
    }

    private static bool TryParseIsoDate(string? rawDate, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(rawDate))
        {
            return false;
        }

        var trimmed = rawDate.Trim();
        if (DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        if (trimmed.Length > 10
            && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
        {
            date = DateOnly.FromDateTime(dto.Date);
            return true;
        }

        return false;
    }

    private static bool TryParseDecimal(string? rawValue, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        var compact = rawValue.Trim()
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal);

        var lastComma = compact.LastIndexOf(',');
        var lastDot = compact.LastIndexOf('.');

        if (lastComma >= 0 && lastDot < 0)
        {
            compact = compact.Replace(',', '.');
        }
        else if (lastComma >= 0 && lastDot >= 0)
        {
            if (lastComma > lastDot)
            {
                compact = compact.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.');
            }
            else
            {
                compact = compact.Replace(",", string.Empty, StringComparison.Ordinal);
            }
        }

        return decimal.TryParse(
            compact,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);
    }

    private static bool IsSecurityViolation(XmlException ex) =>
        ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("prohibited", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("MaxCharactersFromEntities", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("external entity", StringComparison.OrdinalIgnoreCase);

    private static XElement? FindElement(XContainer? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));

    private static IEnumerable<XElement> FindElements(XContainer? parent, string localName) =>
        parent?.Elements().Where(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal))
        ?? Enumerable.Empty<XElement>();

    private static string? GetElementValue(XContainer? parent, string localName) =>
        FindElement(parent, localName)?.Value.Trim();

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim();
}
