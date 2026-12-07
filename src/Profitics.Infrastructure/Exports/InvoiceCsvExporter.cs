using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Exports;

/// <summary>
/// Exports invoice summaries to a Polish UTF-8 BOM CSV file delimited by semicolons (<c>;</c>).
/// </summary>
public sealed class InvoiceCsvExporter : IInvoiceCsvExporter
{
    private static readonly CultureInfo PolishCulture = CultureInfo.GetCultureInfo("pl-PL");

    private static readonly string[] Headers =
    [
        "Numer faktury",
        "Numer KSeF",
        "Kontrahent",
        "NIP",
        "Data wystawienia",
        "Termin płatności",
        "Netto",
        "VAT",
        "Brutto",
        "Waluta",
        "Kategoria",
        "Status płatności",
        "Forma płatności",
        "Źródło"
    ];

    public byte[] Export(IReadOnlyList<InvoiceSummaryDto> invoices)
    {
        ArgumentNullException.ThrowIfNull(invoices);

        var config = new CsvConfiguration(PolishCulture)
        {
            Delimiter = ";",
            HasHeaderRecord = true
        };

        using var memoryStream = new MemoryStream();
        using (var streamWriter = new StreamWriter(memoryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
        using (var csvWriter = new CsvWriter(streamWriter, config))
        {
            foreach (var header in Headers)
            {
                csvWriter.WriteField(header);
            }

            csvWriter.NextRecord();

            foreach (var invoice in invoices)
            {
                csvWriter.WriteField(invoice.InvoiceNumber);
                csvWriter.WriteField(invoice.KsefNumber ?? string.Empty);
                csvWriter.WriteField(invoice.SupplierName);
                csvWriter.WriteField(invoice.SupplierNip ?? string.Empty);
                csvWriter.WriteField(invoice.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                csvWriter.WriteField(invoice.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                csvWriter.WriteField(invoice.TotalNet.ToString("F2", PolishCulture));
                csvWriter.WriteField(invoice.TotalVat.ToString("F2", PolishCulture));
                csvWriter.WriteField(invoice.TotalGross.ToString("F2", PolishCulture));
                csvWriter.WriteField(invoice.Currency);
                csvWriter.WriteField(invoice.CategoryName);
                csvWriter.WriteField(FormatPaymentStatus(invoice.PaymentStatus));
                csvWriter.WriteField(FormatPaymentMethod(invoice.PaymentMethod));
                csvWriter.WriteField(FormatIngestionSource(invoice.IngestionSource));
                csvWriter.NextRecord();
            }

            csvWriter.Flush();
        }

        return memoryStream.ToArray();
    }

    private static string FormatPaymentStatus(PaymentStatus status) => status switch
    {
        PaymentStatus.Unpaid => "Nieopłacona",
        PaymentStatus.PartiallyPaid => "Częściowo opłacona",
        PaymentStatus.Paid => "Opłacona",
        PaymentStatus.Overdue => "Przeterminowana",
        _ => status.ToString()
    };

    private static string FormatPaymentMethod(PaymentMethod? method) => method switch
    {
        PaymentMethod.BankTransfer => "Przelew",
        PaymentMethod.Cash => "Gotówka",
        PaymentMethod.Card => "Karta",
        PaymentMethod.Other => "Inna",
        null => string.Empty,
        _ => method.Value.ToString()
    };

    private static string FormatIngestionSource(IngestionSource source) => source switch
    {
        IngestionSource.ManualUpload => "Import XML",
        IngestionSource.KsefApi => "KSeF API",
        IngestionSource.DemoSeeder => "Dane demo",
        IngestionSource.ManualExpense => "Koszt ręczny",
        _ => source.ToString()
    };
}
