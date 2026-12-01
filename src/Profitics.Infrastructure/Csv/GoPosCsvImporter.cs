using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Csv;

/// <summary>
/// Parses real 10-column GoPOS product sales CSV exports (and legacy semicolon/CP1250 variants),
/// handling Polish formatting, flexible column aliases, and natural-key aggregation within a batch.
/// </summary>
public sealed class GoPosCsvImporter : IGoPosCsvImporter
{
    private static readonly CultureInfo PolishCulture = CultureInfo.GetCultureInfo("pl-PL");

    private static readonly string[] SupportedDateFormats =
    [
        "d.MM.yyyy",
        "dd.MM.yyyy",
        "yyyy-MM-dd",
        "d-MM-yyyy",
        "dd-MM-yyyy",
        "yyyy/MM/dd",
        "d.M.yyyy",
        "d-M-yyyy"
    ];

    private static readonly string[] SaleDateAliases =
        ["Data utworzenia", "Data", "Data sprzedaży", "Data sprzedazy", "Dzień", "Dzien", "Date", "SaleDate"];

    private static readonly string[] ReceiptNumberAliases =
        ["Numer rachunku", "Nr rachunku", "Rachunek", "ReceiptNumber"];

    private static readonly string[] ProductNameAliases =
        ["Produkt", "Nazwa produktu", "Pozycja", "Product", "ProductName"];

    private static readonly string[] QuantityAliases =
        ["Ilość sprzedanych", "Ilosc sprzedanych", "Ilość", "Ilosc", "Quantity"];

    private static readonly string[] GrossSalesAliases =
        ["Wartość sprzedaży", "Wartosc sprzedazy", "Sprzedaż brutto", "Sprzedaz brutto", "Brutto", "GrossSales"];

    private static readonly string[] NetSalesAliases =
        ["Wartość sprzedaży netto", "Wartosc sprzedazy netto", "Sprzedaż netto", "Sprzedaz netto", "Netto", "NetSales"];

    private static readonly string[] DiscountAmountAliases =
        ["Wartość zniżek", "Wartosc znizek", "Zniżki", "Znizki", "Rabaty", "DiscountAmount"];

    private static readonly string[] GrossWithoutDiscountAliases =
        ["Wartość bez zniżek", "Wartosc bez znizek", "GrossWithoutDiscount"];

    private static readonly string[] PosProfitAliases =
        ["Zysk", "Profit", "PosProfit"];

    private static readonly string[] TheoreticalCostAliases =
        ["Koszt", "Koszt recepturowy", "TheoreticalCost", "Cost"];

    private static readonly string[] SalesCategoryAliases =
        ["Kategoria", "Grupa", "Grupa sprzedażowa", "Grupa sprzedazowa", "SalesGroup", "Category"];

    static GoPosCsvImporter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Result<ParsedSalesCsvDto> Parse(byte[] csvBytes, GoPosColumnMapping? columnMapping = null)
    {
        if (csvBytes is null || csvBytes.Length == 0)
        {
            return DomainErrors.SalesCsv.EmptyFile;
        }

        var csvSha256Hash = Convert.ToHexString(SHA256.HashData(csvBytes)).ToLowerInvariant();
        var offset = HasUtf8Bom(csvBytes) ? 3 : 0;
        if (csvBytes.Length <= offset)
        {
            return DomainErrors.SalesCsv.EmptyFile;
        }

        var csvText = DecodeCsvText(csvBytes, offset);
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return DomainErrors.SalesCsv.EmptyFile;
        }

        var delimiter = DetectDelimiter(csvText);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter,
            HasHeaderRecord = true,
            TrimOptions = TrimOptions.Trim,
            MissingFieldFound = null,
            BadDataFound = null,
            IgnoreBlankLines = true
        };

        try
        {
            using var reader = new StringReader(csvText);
            using var csv = new CsvReader(reader, config);

            if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is null || csv.HeaderRecord.Length == 0)
            {
                return DomainErrors.SalesCsv.EmptyFile;
            }

            var headers = csv.HeaderRecord
                .Select(h => (h ?? string.Empty).Trim())
                .ToArray();

            var saleDateIdx = ResolveColumnIndex(headers, columnMapping?.SaleDateColumn, SaleDateAliases);
            if (saleDateIdx < 0)
            {
                return DomainErrors.SalesCsv.MissingRequiredColumn(columnMapping?.SaleDateColumn ?? "SaleDate");
            }

            var productNameIdx = ResolveColumnIndex(headers, columnMapping?.ProductNameColumn, ProductNameAliases);
            if (productNameIdx < 0)
            {
                return DomainErrors.SalesCsv.MissingRequiredColumn(columnMapping?.ProductNameColumn ?? "ProductName");
            }

            var netSalesIdx = ResolveColumnIndex(headers, columnMapping?.NetSalesColumn, NetSalesAliases);
            if (netSalesIdx < 0)
            {
                return DomainErrors.SalesCsv.MissingRequiredColumn(columnMapping?.NetSalesColumn ?? "NetSales");
            }

            var receiptNumberIdx = ResolveColumnIndex(headers, columnMapping?.ReceiptNumberColumn, ReceiptNumberAliases);
            var quantityIdx = ResolveColumnIndex(headers, columnMapping?.QuantityColumn, QuantityAliases);
            var grossSalesIdx = ResolveColumnIndex(headers, columnMapping?.GrossSalesColumn, GrossSalesAliases);
            var discountAmountIdx = ResolveColumnIndex(headers, columnMapping?.DiscountAmountColumn, DiscountAmountAliases);
            var grossWithoutDiscountIdx = ResolveColumnIndex(headers, columnMapping?.GrossWithoutDiscountColumn, GrossWithoutDiscountAliases);
            var posProfitIdx = ResolveColumnIndex(headers, columnMapping?.PosProfitColumn, PosProfitAliases);
            var theoreticalCostIdx = ResolveColumnIndex(headers, columnMapping?.TheoreticalCostColumn, TheoreticalCostAliases);
            var salesCategoryIdx = ResolveColumnIndex(headers, columnMapping?.SalesCategoryColumn, SalesCategoryAliases);

            var aggregated = new List<AggregatedSalesRow>();
            var keyToIndex = new Dictionary<SalesBatchKey, int>(SalesBatchKeyComparer.Instance);

            while (csv.Read())
            {
                if (IsRowEffectivelyEmpty(csv))
                {
                    continue;
                }

                var rowNumber = csv.Parser.Row;

                var rawDate = GetFieldOrNull(csv, saleDateIdx);
                if (!TryParseSaleDate(rawDate, out var saleDate))
                {
                    return DomainErrors.SalesCsv.InvalidRow(rowNumber, $"Invalid sale date '{rawDate ?? string.Empty}'.");
                }

                var rawProductName = GetFieldOrNull(csv, productNameIdx);
                var displayName = ProductNameNormalizer.NormalizeDisplay(rawProductName);
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    return DomainErrors.SalesCsv.InvalidRow(rowNumber, "Product name cannot be empty.");
                }

                if (displayName.Length > 256)
                {
                    displayName = displayName[..256];
                }

                var normalizedProductName = ProductNameNormalizer.NormalizeKey(displayName);
                if (normalizedProductName.Length > 256)
                {
                    normalizedProductName = normalizedProductName[..256];
                }

                var rawReceipt = GetFieldOrNull(csv, receiptNumberIdx);
                var receiptNumber = string.IsNullOrWhiteSpace(rawReceipt) ? "SUMMARY" : rawReceipt;
                if (receiptNumber.Length > 64)
                {
                    receiptNumber = receiptNumber[..64];
                }

                var rawNetSales = GetFieldOrNull(csv, netSalesIdx);
                if (!TryParsePolishDecimal(rawNetSales, out var netSales))
                {
                    return DomainErrors.SalesCsv.InvalidRow(rowNumber, $"Invalid net sales value '{rawNetSales ?? string.Empty}'.");
                }

                if (!TryParseOptionalDecimal(csv, quantityIdx, 1m, rowNumber, "quantity", out var quantity, out var qtyError))
                {
                    return qtyError!;
                }

                if (!TryParseOptionalDecimal(csv, grossSalesIdx, netSales, rowNumber, "gross sales", out var grossSales, out var grossError))
                {
                    return grossError!;
                }

                if (!TryParseOptionalDecimal(csv, discountAmountIdx, 0m, rowNumber, "discount amount", out var discountAmount, out var discountError))
                {
                    return discountError!;
                }

                if (!TryParseOptionalDecimal(csv, grossWithoutDiscountIdx, grossSales + discountAmount, rowNumber, "gross without discount", out var grossWithoutDiscount, out var grossNoDiscountError))
                {
                    return grossNoDiscountError!;
                }

                if (!TryParseOptionalDecimal(csv, posProfitIdx, 0m, rowNumber, "POS profit", out var posProfit, out var profitError))
                {
                    return profitError!;
                }

                if (!TryParseOptionalDecimal(csv, theoreticalCostIdx, 0m, rowNumber, "theoretical cost", out var theoreticalCost, out var costError))
                {
                    return costError!;
                }

                var explicitCategory = ParseExplicitCategory(GetFieldOrNull(csv, salesCategoryIdx));

                var key = new SalesBatchKey(saleDate, receiptNumber, normalizedProductName);
                if (keyToIndex.TryGetValue(key, out var existingIndex))
                {
                    aggregated[existingIndex].Accumulate(
                        quantity,
                        grossSales,
                        netSales,
                        discountAmount,
                        grossWithoutDiscount,
                        posProfit,
                        theoreticalCost,
                        explicitCategory);
                }
                else
                {
                    keyToIndex[key] = aggregated.Count;
                    aggregated.Add(new AggregatedSalesRow(
                        saleDate,
                        receiptNumber,
                        displayName,
                        normalizedProductName,
                        quantity,
                        grossSales,
                        netSales,
                        discountAmount,
                        grossWithoutDiscount,
                        posProfit,
                        theoreticalCost,
                        explicitCategory));
                }
            }

            if (aggregated.Count == 0)
            {
                return DomainErrors.SalesCsv.EmptyFile;
            }

            var dateFrom = aggregated[0].SaleDate;
            var dateTo = aggregated[0].SaleDate;
            var rows = new List<ParsedSalesRowDto>(aggregated.Count);

            foreach (var item in aggregated)
            {
                if (item.SaleDate < dateFrom)
                {
                    dateFrom = item.SaleDate;
                }

                if (item.SaleDate > dateTo)
                {
                    dateTo = item.SaleDate;
                }

                rows.Add(item.ToDto());
            }

            return new ParsedSalesCsvDto(csvSha256Hash, dateFrom, dateTo, rows);
        }
        catch (CsvHelperException ex)
        {
            var rowNumber = ex.Context?.Parser?.Row ?? 1;
            return DomainErrors.SalesCsv.InvalidRow(rowNumber, ex.Message);
        }
    }

    private static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static string DecodeCsvText(byte[] csvBytes, int offset)
    {
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(csvBytes, offset, csvBytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1250).GetString(csvBytes, offset, csvBytes.Length - offset);
        }
    }

    private static string DetectDelimiter(string csvText)
    {
        var commaCount = 0;
        var semicolonCount = 0;
        var inQuotes = false;
        var i = 0;

        while (i < csvText.Length && (csvText[i] == '\r' || csvText[i] == '\n' || csvText[i] == ' ' || csvText[i] == '\t'))
        {
            i++;
        }

        for (; i < csvText.Length; i++)
        {
            var ch = csvText[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < csvText.Length && csvText[i + 1] == '"')
                {
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (!inQuotes)
            {
                if (ch == '\r' || ch == '\n')
                {
                    break;
                }

                if (ch == ';')
                {
                    semicolonCount++;
                }
                else if (ch == ',')
                {
                    commaCount++;
                }
            }
        }

        return semicolonCount > commaCount ? ";" : ",";
    }

    private static int ResolveColumnIndex(string[] headers, string? explicitOverride, params string[] aliases)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
        {
            var target = explicitOverride.Trim();
            for (var i = 0; i < headers.Length; i++)
            {
                if (string.Equals(headers[i], target, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        foreach (var alias in aliases)
        {
            for (var i = 0; i < headers.Length; i++)
            {
                if (string.Equals(headers[i], alias, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static bool IsRowEffectivelyEmpty(CsvReader csv)
    {
        var count = csv.Parser.Count;
        for (var i = 0; i < count; i++)
        {
            if (!string.IsNullOrWhiteSpace(csv.GetField(i)))
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetFieldOrNull(CsvReader csv, int index)
    {
        if (index < 0 || index >= csv.Parser.Count)
        {
            return null;
        }

        var raw = csv.GetField(index);
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static bool TryParseOptionalDecimal(
        CsvReader csv,
        int columnIndex,
        decimal fallbackValue,
        int rowNumber,
        string fieldLabel,
        out decimal value,
        out Error? error)
    {
        error = null;
        if (columnIndex < 0)
        {
            value = fallbackValue;
            return true;
        }

        var raw = GetFieldOrNull(csv, columnIndex);
        if (raw is null)
        {
            value = fallbackValue;
            return true;
        }

        if (!TryParsePolishDecimal(raw, out value))
        {
            error = DomainErrors.SalesCsv.InvalidRow(rowNumber, $"Invalid {fieldLabel} value '{raw}'.");
            return false;
        }

        return true;
    }

    private static bool TryParseSaleDate(string? rawDate, out DateOnly saleDate)
    {
        if (string.IsNullOrWhiteSpace(rawDate))
        {
            saleDate = default;
            return false;
        }

        return DateOnly.TryParseExact(rawDate, SupportedDateFormats, PolishCulture, DateTimeStyles.None, out saleDate) ||
               DateOnly.TryParseExact(rawDate, SupportedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out saleDate);
    }

    private static bool TryParsePolishDecimal(string? raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (!char.IsWhiteSpace(ch))
            {
                sb.Append(ch);
            }
        }

        if (sb.Length == 0)
        {
            return false;
        }

        var compact = sb.ToString();
        var lastComma = compact.LastIndexOf(',');
        var lastDot = compact.LastIndexOf('.');

        string normalized;
        if (lastComma >= 0 && lastDot >= 0)
        {
            normalized = lastComma > lastDot
                ? compact.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.')
                : compact.Replace(",", string.Empty, StringComparison.Ordinal);
        }
        else if (lastComma >= 0)
        {
            var firstComma = compact.IndexOf(',');
            normalized = firstComma != lastComma
                ? compact.Replace(",", string.Empty, StringComparison.Ordinal)
                : compact.Replace(',', '.');
        }
        else
        {
            var firstDot = compact.IndexOf('.');
            normalized = firstDot >= 0 && firstDot != lastDot
                ? compact.Replace(".", string.Empty, StringComparison.Ordinal)
                : compact;
        }

        return decimal.TryParse(
            normalized,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);
    }

    private static SalesCategory? ParseExplicitCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "kuchnia" or "food" or "jedzenie" or "kitchen" => SalesCategory.Kitchen,
            "bar" or "napoje" or "alkohole" or "beverage" or "beverages" or "drinks" => SalesCategory.Bar,
            "opakowania" or "opakowanie" or "packaging" => SalesCategory.Packaging,
            "wykluczone" or "excluded" or "napiwek" or "napiwki" or "tip" or "tips" or "serwis" => SalesCategory.Excluded,
            _ => null
        };
    }

    private readonly record struct SalesBatchKey(
        DateOnly SaleDate,
        string ReceiptNumber,
        string NormalizedProductName);

    private sealed class SalesBatchKeyComparer : IEqualityComparer<SalesBatchKey>
    {
        public static readonly SalesBatchKeyComparer Instance = new();

        public bool Equals(SalesBatchKey x, SalesBatchKey y) =>
            x.SaleDate == y.SaleDate &&
            string.Equals(x.ReceiptNumber, y.ReceiptNumber, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.NormalizedProductName, y.NormalizedProductName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(SalesBatchKey obj)
        {
            var hash = new HashCode();
            hash.Add(obj.SaleDate);
            hash.Add(obj.ReceiptNumber, StringComparer.OrdinalIgnoreCase);
            hash.Add(obj.NormalizedProductName, StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }

    private sealed class AggregatedSalesRow
    {
        public AggregatedSalesRow(
            DateOnly saleDate,
            string receiptNumber,
            string productName,
            string normalizedProductName,
            decimal quantity,
            decimal grossSales,
            decimal netSales,
            decimal discountAmount,
            decimal grossWithoutDiscount,
            decimal posProfit,
            decimal theoreticalCost,
            SalesCategory? explicitCsvCategory)
        {
            SaleDate = saleDate;
            ReceiptNumber = receiptNumber;
            ProductName = productName;
            NormalizedProductName = normalizedProductName;
            Quantity = quantity;
            GrossSales = grossSales;
            NetSales = netSales;
            DiscountAmount = discountAmount;
            GrossWithoutDiscount = grossWithoutDiscount;
            PosProfit = posProfit;
            TheoreticalCost = theoreticalCost;
            ExplicitCsvCategory = explicitCsvCategory;
        }

        public DateOnly SaleDate { get; }
        private string ReceiptNumber { get; }
        private string ProductName { get; }
        private string NormalizedProductName { get; }
        private decimal Quantity { get; set; }
        private decimal GrossSales { get; set; }
        private decimal NetSales { get; set; }
        private decimal DiscountAmount { get; set; }
        private decimal GrossWithoutDiscount { get; set; }
        private decimal PosProfit { get; set; }
        private decimal TheoreticalCost { get; set; }
        private SalesCategory? ExplicitCsvCategory { get; set; }

        public void Accumulate(
            decimal quantity,
            decimal grossSales,
            decimal netSales,
            decimal discountAmount,
            decimal grossWithoutDiscount,
            decimal posProfit,
            decimal theoreticalCost,
            SalesCategory? explicitCsvCategory)
        {
            Quantity += quantity;
            GrossSales += grossSales;
            NetSales += netSales;
            DiscountAmount += discountAmount;
            GrossWithoutDiscount += grossWithoutDiscount;
            PosProfit += posProfit;
            TheoreticalCost += theoreticalCost;
            ExplicitCsvCategory ??= explicitCsvCategory;
        }

        public ParsedSalesRowDto ToDto() => new(
            SaleDate,
            ReceiptNumber,
            ProductName,
            NormalizedProductName,
            decimal.Round(Quantity, 3, MidpointRounding.AwayFromZero),
            decimal.Round(GrossSales, 2, MidpointRounding.AwayFromZero),
            decimal.Round(NetSales, 2, MidpointRounding.AwayFromZero),
            decimal.Round(DiscountAmount, 2, MidpointRounding.AwayFromZero),
            decimal.Round(GrossWithoutDiscount, 2, MidpointRounding.AwayFromZero),
            decimal.Round(PosProfit, 2, MidpointRounding.AwayFromZero),
            decimal.Round(TheoreticalCost, 2, MidpointRounding.AwayFromZero),
            ExplicitCsvCategory);
    }
}
