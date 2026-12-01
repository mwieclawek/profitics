using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Profitics.IntegrationTests.Infrastructure;

public static class TestDataFactory
{
    private static readonly XNamespace Fa2Ns = "http://crd.gov.pl/wzor/2023/06/29/12648/";

    public sealed record TestInvoiceLineInput(
        string ProductName,
        string UnitOfMeasure,
        decimal Quantity,
        decimal UnitNetPrice,
        string VatRateCode = "8");

    public static byte[] BuildKsefFa2Xml(
        string invoiceNumber,
        string supplierNip,
        string supplierName,
        DateOnly issueDate,
        DateOnly dueDate,
        IReadOnlyList<TestInvoiceLineInput> lines,
        string? ksefNumber = null,
        bool isInitiallyPaid = false,
        string buyerNip = "9990000089")
    {
        decimal totalNet = 0m;
        decimal totalVat = 0m;

        var lineElements = new List<XElement>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var netAmount = decimal.Round(line.Quantity * line.UnitNetPrice, 2, MidpointRounding.AwayFromZero);
            var vatMultiplier = line.VatRateCode switch
            {
                "23" => 0.23m,
                "8" => 0.08m,
                "5" => 0.05m,
                _ => 0.00m
            };
            var vatAmount = decimal.Round(netAmount * vatMultiplier, 2, MidpointRounding.AwayFromZero);
            totalNet += netAmount;
            totalVat += vatAmount;

            lineElements.Add(new XElement(
                Fa2Ns + "FaWiersz",
                new XElement(Fa2Ns + "NrWierszaFa", i + 1),
                new XElement(Fa2Ns + "P_7", line.ProductName),
                new XElement(Fa2Ns + "P_8A", line.UnitOfMeasure),
                new XElement(Fa2Ns + "P_8B", line.Quantity.ToString("0.####", CultureInfo.InvariantCulture)),
                new XElement(Fa2Ns + "P_9A", line.UnitNetPrice.ToString("0.0000", CultureInfo.InvariantCulture)),
                new XElement(Fa2Ns + "P_11", netAmount.ToString("0.00", CultureInfo.InvariantCulture)),
                new XElement(Fa2Ns + "P_12", line.VatRateCode)));
        }

        var totalGross = totalNet + totalVat;

        var naglowek = new XElement(
            Fa2Ns + "Naglowek",
            new XElement(
                Fa2Ns + "KodFormularza",
                new XAttribute("kodSystemowy", "FA (2)"),
                new XAttribute("wersjaSchemy", "1-0E"),
                "FA"),
            new XElement(Fa2Ns + "WariantFormularza", "2"),
            new XElement(Fa2Ns + "DataWytworzeniaFa", issueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T09:00:00Z"));

        if (!string.IsNullOrWhiteSpace(ksefNumber))
        {
            naglowek.Add(new XElement(Fa2Ns + "NumerKSeF", ksefNumber));
        }

        var platnosc = isInitiallyPaid
            ? new XElement(
                Fa2Ns + "Platnosc",
                new XElement(Fa2Ns + "Zaplacono", "1"),
                new XElement(Fa2Ns + "DataZaplaty", dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
            : new XElement(
                Fa2Ns + "Platnosc",
                new XElement(
                    Fa2Ns + "TerminPlatnosci",
                    new XElement(Fa2Ns + "Termin", dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));

        var fa = new XElement(
            Fa2Ns + "Fa",
            new XElement(Fa2Ns + "KodWaluty", "PLN"),
            new XElement(Fa2Ns + "P_1", issueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement(Fa2Ns + "P_2", invoiceNumber),
            new XElement(Fa2Ns + "P_6", issueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement(Fa2Ns + "P_13_1", totalNet.ToString("0.00", CultureInfo.InvariantCulture)),
            new XElement(Fa2Ns + "P_14_1", totalVat.ToString("0.00", CultureInfo.InvariantCulture)),
            new XElement(Fa2Ns + "P_15", totalGross.ToString("0.00", CultureInfo.InvariantCulture)));

        foreach (var lineElement in lineElements)
        {
            fa.Add(lineElement);
        }

        fa.Add(platnosc);

        var root = new XElement(
            Fa2Ns + "Faktura",
            naglowek,
            new XElement(
                Fa2Ns + "Podmiot1",
                new XElement(
                    Fa2Ns + "DaneIdentyfikacyjne",
                    new XElement(Fa2Ns + "NIP", supplierNip),
                    new XElement(Fa2Ns + "Nazwa", supplierName))),
            new XElement(
                Fa2Ns + "Podmiot2",
                new XElement(
                    Fa2Ns + "DaneIdentyfikacyjne",
                    new XElement(Fa2Ns + "NIP", buyerNip),
                    new XElement(Fa2Ns + "Nazwa", "Bistro Pod Złotą Choinką Sp. z o.o. - DEMO"))),
            fa);

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        return Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting));
    }
}
