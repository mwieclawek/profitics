using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Profitics.Infrastructure.Seeding;

/// <summary>
/// Metadata and UTF-8 XML payload for a synthetic KSeF FA(2) or FA(3) invoice document.
/// </summary>
public sealed record SyntheticKsefInvoiceDocument(
    string FileName,
    string? ExplicitKsefNumber,
    byte[] XmlBytes,
    string SupplierNip,
    string SupplierName,
    string InvoiceNumber,
    DateOnly IssueDate,
    DateOnly DueDate,
    bool IsInitiallyPaid,
    string SchemaVersion,
    decimal TotalGross,
    bool MarkAsPartiallyPaidInDemo = false);

/// <summary>
/// Generates 3 months (today.AddDays(-85)..today) of valid synthetic KSeF FA(2) and FA(3) XML invoices
/// using strictly synthetic 999* modulo-11 NIPs for Polish HoReCa demo scenarios.
/// </summary>
public static class SyntheticKsefXmlGenerator
{
    public const string BuyerNip = "9990000089";
    public const string BuyerName = "Bistro Pod Złotą Choinką Sp. z o.o. - DEMO";

    public const string GastroHurtNip = "9990000014";
    public const string BrowarNip = "9990000020";
    public const string EkoEnergiaNip = "9990000037";
    public const string KamienicaNip = "9990000043";
    public const string CzystyLokalNip = "9990000066";
    public const string MakroMixNip = "9990000072";

    private static readonly XNamespace Fa2Ns = "http://crd.gov.pl/wzor/2023/06/29/12648/";
    private static readonly XNamespace Fa3Ns = "http://crd.gov.pl/wzor/2025/06/25/13775/";

    private sealed record LineSpec(
        string ProductName,
        string UnitOfMeasure,
        decimal Quantity,
        decimal UnitNetPrice,
        string VatRateCode);

    private sealed record InvoiceSpec(
        string SchemaVersion,
        string SupplierNip,
        string SupplierName,
        string InvoiceNumber,
        DateOnly IssueDate,
        DateOnly? SaleDate,
        DateOnly DueDate,
        bool IsInitiallyPaid,
        DateOnly? PaidDate,
        string? TerminOpis,
        bool IncludeKsefNumber,
        bool MarkPartiallyPaid,
        IReadOnlyList<LineSpec> Lines);

    public static IReadOnlyList<SyntheticKsefInvoiceDocument> Generate(DateOnly today)
    {
        var specs = BuildInvoiceSpecs(today);
        var documents = new List<SyntheticKsefInvoiceDocument>(specs.Count);

        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            var sequence = i + 1;
            var ksefNumber = spec.IncludeKsefNumber
                ? $"{spec.SupplierNip}-{spec.IssueDate:yyyyMMdd}-{sequence:D6}DEMO-01"
                : null;

            var doc = BuildDocument(spec, ksefNumber, sequence);
            documents.Add(doc);
        }

        return documents;
    }

    private static List<InvoiceSpec> BuildInvoiceSpecs(DateOnly today)
    {
        return
        [
            // --- Month -3 (today-85 .. today-60) --- FA(2) ---
            new(
                "FA (2)",
                GastroHurtNip,
                "GastroHurt Sp. z o.o. - DEMO",
                $"FV/GH/{today.AddDays(-84):yyyy/MM}/001",
                today.AddDays(-84),
                today.AddDays(-84),
                today.AddDays(-70),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-72),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Filet z łososia świeży", "kg", 120m, 48.00m, "5"),
                    new("Masło ekstra 82%", "kg", 150m, 26.00m, "5"),
                    new("Polędwica wołowa", "kg", 80m, 82.00m, "5"),
                    new("Oliwa z oliwek Extra Virgin 5L", "szt.", 30m, 140.00m, "8")
                ]),
            new(
                "FA (2)",
                BrowarNip,
                "Browar i Alkohole Polskie S.A. - DEMO",
                $"FV/BAP/{today.AddDays(-80):yyyy/MM}/014",
                today.AddDays(-80),
                today.AddDays(-80),
                today.AddDays(-66),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-67),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Kawa ziarnista Arabica 1kg", "kg", 40m, 69.00m, "23"),
                    new("Piwo rzemieślnicze IPA 30L", "szt.", 12m, 320.00m, "23"),
                    new("Tonik rzemieślniczy 24x200ml", "op.", 15m, 78.00m, "23")
                ]),
            new(
                "FA (2)",
                EkoEnergiaNip,
                "EkoEnergia Dystrybucja Sp. z o.o. - DEMO",
                $"EE/{today.AddDays(-75):yyyy/MM}/1041",
                today.AddDays(-75),
                today.AddDays(-76),
                today.AddDays(-61),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-62),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Energia elektryczna - lokal gastronomiczny", "kwh", 3100m, 1.05m, "23")
                ]),
            new(
                "FA (2)",
                KamienicaNip,
                "Kamienica Rynek Nieruchomości Sp. z o.o. - DEMO",
                $"KRN/CZ/{today.AddDays(-72):yyyy/MM}/01",
                today.AddDays(-72),
                today.AddDays(-72),
                today.AddDays(-58),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-60),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Czynsz najmu lokalu gastronomicznego", "usł.", 1m, 11500.00m, "23")
                ]),
            new(
                "FA (2)",
                CzystyLokalNip,
                "CzystyLokal Opakowania i Chemia Sp. j. - DEMO",
                $"CL/{today.AddDays(-68):yyyy/MM}/089",
                today.AddDays(-68),
                today.AddDays(-68),
                today.AddDays(-54),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-55),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Rękawiczki nitrylowe czarne 100szt.", "op.", 30m, 24.00m, "23"),
                    new("Opakowanie na wynos ekologiczne 50szt.", "op.", 20m, 38.00m, "23")
                ]),

            // --- Month -2 (today-59 .. today-30) ---
            new(
                "FA (2)",
                GastroHurtNip,
                "GastroHurt Sp. z o.o. - DEMO",
                $"FV/GH/{today.AddDays(-52):yyyy/MM}/042",
                today.AddDays(-52),
                today.AddDays(-52),
                today.AddDays(-38),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-39),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Filet z łososia świeży", "kg", 110m, 48.00m, "5"),
                    new("Masło ekstra 82%", "kg", 140m, 26.00m, "5"),
                    new("Polędwica wołowa", "kg", 75m, 83.00m, "5"),
                    new("Ser mozzarella fior di latte", "kg", 100m, 34.00m, "5")
                ]),
            new(
                "FA (2)",
                BrowarNip,
                "Browar i Alkohole Polskie S.A. - DEMO",
                $"FV/BAP/{today.AddDays(-48):yyyy/MM}/058",
                today.AddDays(-48),
                today.AddDays(-48),
                today.AddDays(-34),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-35),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Kawa ziarnista Arabica 1kg", "kg", 35m, 69.00m, "23"),
                    new("Piwo rzemieślnicze IPA 30L", "szt.", 10m, 320.00m, "23"),
                    new("Wino stołowe wytrawne 0.75L", "szt.", 48m, 28.00m, "23")
                ]),
            new(
                "FA (2)",
                KamienicaNip,
                "Kamienica Rynek Nieruchomości Sp. z o.o. - DEMO",
                $"KRN/CZ/{today.AddDays(-40):yyyy/MM}/02",
                today.AddDays(-40),
                today.AddDays(-40),
                today.AddDays(-26),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-27),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Czynsz najmu lokalu gastronomicznego", "usł.", 1m, 11500.00m, "23")
                ]),
            new(
                "FA (3)",
                MakroMixNip,
                "Hurtownia Wielobranżowa MakroMix - DEMO",
                $"MM/{today.AddDays(-38):yyyy/MM}/311",
                today.AddDays(-38),
                today.AddDays(-38),
                today.AddDays(-24),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-25),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Mąka pszenna typ 00 25kg", "op.", 10m, 75.00m, "5"),
                    new("Oliwa z oliwek Extra Virgin 5L", "szt.", 6m, 140.00m, "8"),
                    new("Rękawiczki nitrylowe czarne 100szt.", "op.", 10m, 24.00m, "23")
                ]),
            new(
                "FA (2)",
                EkoEnergiaNip,
                "EkoEnergia Dystrybucja Sp. z o.o. - DEMO",
                $"EE/{today.AddDays(-36):yyyy/MM}/2198",
                today.AddDays(-36),
                today.AddDays(-37),
                today.AddDays(-7), // Overdue utility bill
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Energia elektryczna - lokal gastronomiczny", "kwh", 3400m, 1.05m, "23")
                ]),

            // --- Rolling 30-day window (today-29 .. today) --- FA(3) ---
            new(
                "FA (3)",
                GastroHurtNip,
                "GastroHurt Sp. z o.o. - DEMO",
                $"FV/GH/{today.AddDays(-28):yyyy/MM}/109",
                today.AddDays(-28),
                today.AddDays(-28),
                today.AddDays(-4), // Overdue kitchen invoice
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Polędwica wołowa", "kg", 55m, 84.00m, "5"),
                    new("Ser mozzarella fior di latte", "kg", 80m, 34.50m, "5")
                ]),
            new(
                "FA (3)",
                GastroHurtNip,
                "GastroHurt Sp. z o.o. - DEMO",
                $"FV/GH/{today.AddDays(-22):yyyy/MM}/124",
                today.AddDays(-22),
                today.AddDays(-22),
                today.AddDays(3), // Due in 3 days; marked PartiallyPaid by DemoDataSeeder
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: true,
                [
                    new("Filet z łososia świeży", "kg", 80m, 55.00m, "5"), // +14.6% hike
                    new("Masło ekstra 82%", "kg", 100m, 29.00m, "5") // +11.5% hike
                ]),
            new(
                "FA (3)",
                MakroMixNip,
                "Hurtownia Wielobranżowa MakroMix - DEMO",
                $"MM/{today.AddDays(-14):yyyy/MM}/482",
                today.AddDays(-14),
                today.AddDays(-14),
                today,
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-12),
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Detergent do zmywarki gastronomicznej 10L", "szt.", 15m, 65.00m, "23"),
                    new("Rękawiczki nitrylowe czarne 100szt.", "op.", 12m, 25.00m, "23"),
                    new("Mąka pszenna typ 00 25kg", "op.", 4m, 76.00m, "5")
                ]),
            new(
                "FA (3)",
                CzystyLokalNip,
                "CzystyLokal Opakowania i Chemia Sp. j. - DEMO",
                $"CL/{today.AddDays(-11):yyyy/MM}/215",
                today.AddDays(-11),
                today.AddDays(-11),
                today.AddDays(10), // Due in 10 days (14d bucket)
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Detergent do zmywarki 10L", "szt.", 12m, 95.00m, "23"),
                    new("Pojemnik obiadowy biodegradowalny 100szt.", "op.", 18m, 48.00m, "23")
                ]),
            new(
                "FA (3)",
                BrowarNip,
                "Browar i Alkohole Polskie S.A. - DEMO",
                $"FV/BAP/{today.AddDays(-10):yyyy/MM}/137",
                today.AddDays(-10),
                today.AddDays(-10),
                today.AddDays(11), // 21 days from IssueDate via TerminOpis
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: "21 dni",
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Kawa ziarnista Arabica 1kg", "kg", 35m, 75.00m, "23"), // +8.7% hike
                    new("Piwo rzemieślnicze IPA 30L", "szt.", 9m, 350.00m, "23"), // +9.4% hike
                    new("Tonik rzemieślniczy 24x200ml", "op.", 12m, 80.00m, "23")
                ]),
            new(
                "FA (3)",
                KamienicaNip,
                "Kamienica Rynek Nieruchomości Sp. z o.o. - DEMO",
                $"KRN/CZ/{today.AddDays(-9):yyyy/MM}/03",
                today.AddDays(-9),
                today.AddDays(-9),
                today.AddDays(5), // Due in 5 days (7d bucket)
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Czynsz najmu lokalu gastronomicznego", "usł.", 1m, 11500.00m, "23")
                ]),
            new(
                "FA (3)",
                GastroHurtNip,
                "GastroHurt Sp. z o.o. - DEMO",
                $"FV/GH/{today.AddDays(-8):yyyy/MM}/158",
                today.AddDays(-8),
                today.AddDays(-8),
                today.AddDays(6), // Due in 6 days (7d bucket)
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Filet z łososia świeży", "kg", 40m, 55.00m, "5"),
                    new("Warzywa sezonowe mix", "kg", 120m, 15.00m, "5")
                ]),
            new(
                "FA (3)",
                EkoEnergiaNip,
                "EkoEnergia Dystrybucja Sp. z o.o. - DEMO",
                $"EE/{today.AddDays(-5):yyyy/MM}/3412",
                today.AddDays(-5),
                today.AddDays(-6),
                today.AddDays(13), // Due in 13 days (14d bucket)
                IsInitiallyPaid: false,
                PaidDate: null,
                TerminOpis: null,
                IncludeKsefNumber: true,
                MarkPartiallyPaid: false,
                [
                    new("Energia elektryczna - lokal gastronomiczny", "kwh", 3250m, 1.08m, "23")
                ]),
            new(
                "FA (3)",
                GastroHurtNip,
                "GastroHurt Sp. z o.o. - DEMO",
                $"FV/GH/{today.AddDays(-3):yyyy/MM}/171",
                today.AddDays(-3),
                today.AddDays(-3),
                today.AddDays(-3),
                IsInitiallyPaid: true,
                PaidDate: today.AddDays(-3),
                TerminOpis: null,
                IncludeKsefNumber: false, // Offline manual invoice without KSeF number
                MarkPartiallyPaid: false,
                [
                    new("Świeże zioła i mikroliście mix", "op.", 15m, 28.00m, "5")
                ])
        ];
    }

    private static SyntheticKsefInvoiceDocument BuildDocument(
        InvoiceSpec spec,
        string? ksefNumber,
        int sequence)
    {
        var ns = spec.SchemaVersion == "FA (3)" ? Fa3Ns : Fa2Ns;
        var variantNumber = spec.SchemaVersion == "FA (3)" ? "3" : "2";

        var calculatedLines = new List<(int LineNo, LineSpec Spec, decimal Net, decimal Vat, decimal Gross)>(spec.Lines.Count);
        for (var i = 0; i < spec.Lines.Count; i++)
        {
            var line = spec.Lines[i];
            var net = decimal.Round(line.Quantity * line.UnitNetPrice, 2, MidpointRounding.AwayFromZero);
            var vatRate = ResolveVatMultiplier(line.VatRateCode);
            var vat = decimal.Round(net * vatRate, 2, MidpointRounding.AwayFromZero);
            var gross = net + vat;
            calculatedLines.Add((i + 1, line, net, vat, gross));
        }

        var net23 = calculatedLines.Where(x => x.Spec.VatRateCode is "23" or "22").Sum(x => x.Net);
        var vat23 = calculatedLines.Where(x => x.Spec.VatRateCode is "23" or "22").Sum(x => x.Vat);
        var net8 = calculatedLines.Where(x => x.Spec.VatRateCode is "8" or "7").Sum(x => x.Net);
        var vat8 = calculatedLines.Where(x => x.Spec.VatRateCode is "8" or "7").Sum(x => x.Vat);
        var net5 = calculatedLines.Where(x => x.Spec.VatRateCode == "5").Sum(x => x.Net);
        var vat5 = calculatedLines.Where(x => x.Spec.VatRateCode == "5").Sum(x => x.Vat);

        var totalNet = calculatedLines.Sum(x => x.Net);
        var totalVat = calculatedLines.Sum(x => x.Vat);
        var totalGross = totalNet + totalVat;

        var headerElement = new XElement(ns + "Naglowek",
            new XElement(ns + "KodFormularza",
                new XAttribute("kodSystemowy", spec.SchemaVersion),
                new XAttribute("wersjaSchemy", "1-0E"),
                "FA"),
            new XElement(ns + "WariantFormularza", variantNumber),
            new XElement(ns + "DataWytworzeniaFa", $"{spec.IssueDate:yyyy-MM-dd}T08:30:00Z"));

        if (!string.IsNullOrWhiteSpace(ksefNumber))
        {
            headerElement.Add(new XElement(ns + "NumerKSeF", ksefNumber));
        }

        var podmiot1 = new XElement(ns + "Podmiot1",
            new XElement(ns + "DaneIdentyfikacyjne",
                new XElement(ns + "NIP", spec.SupplierNip),
                new XElement(ns + "Nazwa", spec.SupplierName)));

        var podmiot2 = new XElement(ns + "Podmiot2",
            new XElement(ns + "DaneIdentyfikacyjne",
                new XElement(ns + "NIP", BuyerNip),
                new XElement(ns + "Nazwa", BuyerName)));

        var faElement = new XElement(ns + "Fa",
            new XElement(ns + "KodWaluty", "PLN"),
            new XElement(ns + "P_1", spec.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement(ns + "P_2", spec.InvoiceNumber));

        if (spec.SaleDate.HasValue)
        {
            faElement.Add(new XElement(ns + "P_6", spec.SaleDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        if (net23 > 0m || vat23 > 0m)
        {
            faElement.Add(new XElement(ns + "P_13_1", FormatDecimal2(net23)));
            faElement.Add(new XElement(ns + "P_14_1", FormatDecimal2(vat23)));
        }

        if (net8 > 0m || vat8 > 0m)
        {
            faElement.Add(new XElement(ns + "P_13_2", FormatDecimal2(net8)));
            faElement.Add(new XElement(ns + "P_14_2", FormatDecimal2(vat8)));
        }

        if (net5 > 0m || vat5 > 0m)
        {
            faElement.Add(new XElement(ns + "P_13_3", FormatDecimal2(net5)));
            faElement.Add(new XElement(ns + "P_14_3", FormatDecimal2(vat5)));
        }

        faElement.Add(new XElement(ns + "P_15", FormatDecimal2(totalGross)));

        foreach (var line in calculatedLines)
        {
            faElement.Add(new XElement(ns + "FaWiersz",
                new XElement(ns + "NrWierszaFa", line.LineNo.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "P_7", line.Spec.ProductName),
                new XElement(ns + "P_8A", line.Spec.UnitOfMeasure),
                new XElement(ns + "P_8B", line.Spec.Quantity.ToString("0.####", CultureInfo.InvariantCulture)),
                new XElement(ns + "P_9A", line.Spec.UnitNetPrice.ToString("0.0000", CultureInfo.InvariantCulture)),
                new XElement(ns + "P_11", FormatDecimal2(line.Net)),
                new XElement(ns + "P_12", line.Spec.VatRateCode)));
        }

        var platnosc = new XElement(ns + "Platnosc");
        if (spec.IsInitiallyPaid)
        {
            platnosc.Add(new XElement(ns + "Zaplacono", "1"));
            platnosc.Add(new XElement(ns + "DataZaplaty",
                (spec.PaidDate ?? spec.IssueDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        else
        {
            var terminPlatnosci = new XElement(ns + "TerminPlatnosci");
            if (!string.IsNullOrWhiteSpace(spec.TerminOpis))
            {
                terminPlatnosci.Add(new XElement(ns + "TerminOpis", spec.TerminOpis));
            }
            else
            {
                terminPlatnosci.Add(new XElement(ns + "Termin",
                    spec.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            }

            platnosc.Add(terminPlatnosci);
        }

        platnosc.Add(new XElement(ns + "FormaPlatnosci", "6"));
        faElement.Add(platnosc);

        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(ns + "Faktura",
                headerElement,
                podmiot1,
                podmiot2,
                faElement));

        using var ms = new MemoryStream();
        using (var writer = new StreamWriter(ms, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
        {
            document.Save(writer, SaveOptions.None);
        }

        var fileName = $"ksef-demo-{sequence:D2}-{spec.SupplierNip}-{spec.IssueDate:yyyyMMdd}.xml";

        return new SyntheticKsefInvoiceDocument(
            fileName,
            ksefNumber,
            ms.ToArray(),
            spec.SupplierNip,
            spec.SupplierName,
            spec.InvoiceNumber,
            spec.IssueDate,
            spec.DueDate,
            spec.IsInitiallyPaid,
            spec.SchemaVersion,
            totalGross,
            spec.MarkPartiallyPaid);
    }

    private static decimal ResolveVatMultiplier(string vatRateCode) =>
        vatRateCode.Trim().ToLowerInvariant() switch
        {
            "23" => 0.23m,
            "22" => 0.22m,
            "8" => 0.08m,
            "7" => 0.07m,
            "5" => 0.05m,
            _ => 0.00m
        };

    private static string FormatDecimal2(decimal value) =>
        value.ToString("0.00", CultureInfo.InvariantCulture);
}
