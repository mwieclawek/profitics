using System.Globalization;
using System.Text;

namespace Profitics.Infrastructure.Seeding;

/// <summary>
/// Generates a 90-day synthetic 10-column GoPOS sales CSV (UTF-8 without BOM, comma delimiter,
/// Polish comma decimals, d.MM.yyyy dates, fractional 0,5/1,5 quantities, trailing-dot product names,
/// tips, packaging, 100%-discounted negative-profit rows, and realistic Kitchen/Bar volumes).
/// </summary>
public static class SyntheticGoPosCsvGenerator
{
    private static readonly CultureInfo PolishCulture = CultureInfo.GetCultureInfo("pl-PL");

    private const string HeaderLine =
        "Data utworzenia,Numer rachunku,Produkt,\"Ilość sprzedanych\",\"Wartość sprzedaży\",\"Wartość sprzedaży netto\",\"Wartość zniżek\",\"Wartość bez zniżek\",\"Zysk\",\"Koszt\"";

    public static byte[] Generate(DateOnly today)
    {
        var sb = new StringBuilder(128 * 1024);
        sb.AppendLine(HeaderLine);

        var startDate = today.AddDays(-89);
        int[] dayCycleOffsets = [-1, 0, 0, 1, 1, 0, -1];

        for (var dayIndex = 0; dayIndex < 90; dayIndex++)
        {
            var saleDate = startDate.AddDays(dayIndex);
            var delta = dayCycleOffsets[dayIndex % 7];
            var receiptSeq = 1;

            // --- Kitchen Sales (~2,025 PLN/day net average) ---
            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Danie główne: Łosoś grillowany",
                qty: 8 + delta,
                unitGross: 68.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 21.00m,
                discountGross: 0m);

            var burgerDiscount = dayIndex % 4 == 0 ? 15.00m : 0.00m;
            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Burger wołowy rzemieślniczy",
                qty: 10 + delta,
                unitGross: 48.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 14.50m,
                discountGross: burgerDiscount);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Pizza Margherita neapolitańska",
                qty: 9 + delta,
                unitGross: 42.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 11.00m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Sałatka Cezar z kurczakiem",
                qty: 7 + delta,
                unitGross: 39.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 10.50m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Zupa dnia krem z pomidorów",
                qty: 9 + delta,
                unitGross: 24.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 5.80m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Deser sernik baskijski",
                qty: 10 + delta,
                unitGross: 29.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 7.20m,
                discountGross: 0m);

            // --- Bar Sales (~917 PLN/day net average) ---
            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Kawa z mlekiem",
                qty: 16 + delta,
                unitGross: 15.00m,
                vatDivisor: 1.23m,
                unitRecipeCost: 2.60m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Piwo rzemieślnicze IPA",
                qty: 12 + delta,
                unitGross: 22.00m,
                vatDivisor: 1.23m,
                unitRecipeCost: 5.40m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Wino stołowe kieliszek",
                qty: 10 + delta,
                unitGross: 26.00m,
                vatDivisor: 1.23m,
                unitRecipeCost: 5.80m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Aperol Spritz",
                qty: 7 + delta,
                unitGross: 34.00m,
                vatDivisor: 1.23m,
                unitRecipeCost: 7.50m,
                discountGross: 0m);

            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Herbata liściasta dzbanek",
                qty: 6 + delta,
                unitGross: 18.00m,
                vatDivisor: 1.23m,
                unitRecipeCost: 2.10m,
                discountGross: 0m);

            // Fractional quantities (0,5 and 1,5) + trailing dot edge case ("Karafka wody.")
            var waterQty = dayIndex % 2 == 0 ? 0.5m : 1.5m;
            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Karafka wody.",
                qty: waterQty,
                unitGross: 16.00m,
                vatDivisor: 1.08m,
                unitRecipeCost: 0.40m,
                discountGross: 0m);

            // --- Packaging (excluded from Food/Beverage Cost %) ---
            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Opakowanie na wynos",
                qty: 4m,
                unitGross: 3.00m,
                vatDivisor: 1.23m,
                unitRecipeCost: 0.80m,
                discountGross: 0m);

            // --- Tips ("Napiwek" -> Excluded from Food/Beverage Cost %) ---
            AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                "Napiwek",
                qty: 1m,
                unitGross: 45.00m,
                vatDivisor: 1.00m,
                unitRecipeCost: 0.00m,
                discountGross: 0m,
                useIntegerFormatWhenWhole: true);

            // --- 100%-discounted meal with negative Zysk (every 10 days, including within last 30 days) ---
            if (dayIndex % 10 == 5)
            {
                AppendRowRaw(
                    sb,
                    saleDate,
                    NextReceipt(dayIndex, ref receiptSeq),
                    "Danie obiadowe",
                    qty: 2m,
                    grossSales: 0.00m,
                    netSales: 0.00m,
                    discountAmount: 66.00m,
                    grossWithoutDiscount: 66.00m,
                    posProfit: -12.22m,
                    theoreticalCost: 12.22m);
            }

            // --- Unmapped product on two recent days to showcase /Rules 1-click assignment ---
            if (dayIndex is 83 or 87)
            {
                AppendSaleRow(sb, saleDate, NextReceipt(dayIndex, ref receiptSeq),
                    "Deska serów rzemieślniczych",
                    qty: 1m,
                    unitGross: 54.00m,
                    vatDivisor: 1.08m,
                    unitRecipeCost: 16.00m,
                    discountGross: 0m);
            }
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
    }

    private static string NextReceipt(int dayIndex, ref int seq)
    {
        var receipt = $"{dayIndex + 1:D3}{seq:D2}";
        seq++;
        return receipt;
    }

    private static void AppendSaleRow(
        StringBuilder sb,
        DateOnly saleDate,
        string receiptNumber,
        string productName,
        decimal qty,
        decimal unitGross,
        decimal vatDivisor,
        decimal unitRecipeCost,
        decimal discountGross,
        bool useIntegerFormatWhenWhole = false)
    {
        var grossWithoutDiscount = decimal.Round(qty * unitGross, 2, MidpointRounding.AwayFromZero);
        var grossSales = Math.Max(0.00m, grossWithoutDiscount - discountGross);
        var netSales = decimal.Round(grossSales / vatDivisor, 2, MidpointRounding.AwayFromZero);
        var theoreticalCost = decimal.Round(qty * unitRecipeCost, 2, MidpointRounding.AwayFromZero);
        var posProfit = decimal.Round(netSales - theoreticalCost, 2, MidpointRounding.AwayFromZero);

        AppendRowRaw(
            sb,
            saleDate,
            receiptNumber,
            productName,
            qty,
            grossSales,
            netSales,
            discountGross,
            grossWithoutDiscount,
            posProfit,
            theoreticalCost,
            useIntegerFormatWhenWhole);
    }

    private static void AppendRowRaw(
        StringBuilder sb,
        DateOnly saleDate,
        string receiptNumber,
        string productName,
        decimal qty,
        decimal grossSales,
        decimal netSales,
        decimal discountAmount,
        decimal grossWithoutDiscount,
        decimal posProfit,
        decimal theoreticalCost,
        bool useIntegerFormatWhenWhole = false)
    {
        var dateText = saleDate.ToString("d.MM.yyyy", CultureInfo.InvariantCulture);
        var qtyText = qty.ToString("0.###", PolishCulture);

        string FormatAmount(decimal val)
        {
            if (useIntegerFormatWhenWhole && val == decimal.Truncate(val) && val > 0m)
            {
                return val.ToString("0", PolishCulture);
            }

            return val.ToString("0.00", PolishCulture);
        }

        sb.Append('"').Append(dateText).Append("\",");
        sb.Append('"').Append(receiptNumber).Append("\",");
        sb.Append('"').Append(productName.Replace("\"", "\"\"")).Append("\",");
        sb.Append('"').Append(qtyText).Append("\",");
        sb.Append('"').Append(FormatAmount(grossSales)).Append("\",");
        sb.Append('"').Append(FormatAmount(netSales)).Append("\",");
        sb.Append('"').Append(FormatAmount(discountAmount)).Append("\",");
        sb.Append('"').Append(FormatAmount(grossWithoutDiscount)).Append("\",");
        sb.Append('"').Append(FormatAmount(posProfit)).Append("\",");
        sb.Append('"').Append(FormatAmount(theoreticalCost)).Append('"');
        sb.AppendLine();
    }
}
