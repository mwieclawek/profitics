using System.Globalization;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Profitics.Infrastructure.Exports;

/// <summary>
/// Generates a clean A4 Polish invoice / manual expense summary PDF using QuestPDF (Community License).
/// </summary>
public sealed class InvoicePdfGenerator : IInvoicePdfGenerator
{
    private static readonly CultureInfo PolishCulture = CultureInfo.GetCultureInfo("pl-PL");

    static InvoicePdfGenerator()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Generate(InvoiceDetailDto invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(1.5f, Unit.Centimetre);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(x => x.FontSize(9.5f).FontColor(Colors.Grey.Darken4));

                page.Header().Element(c => ComposeHeader(c, invoice));
                page.Content().PaddingVertical(14).Element(c => ComposeContent(c, invoice));
                page.Footer().Element(ComposeFooter);
            });
        });

        return document.GeneratePdf();
    }

    private static void ComposeHeader(IContainer container, InvoiceDetailDto invoice)
    {
        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    left.Item().Text("Profitics — Podsumowanie dokumentu kosztowego")
                        .FontSize(14)
                        .Bold()
                        .FontColor(Colors.Blue.Darken3);

                    left.Item().PaddingTop(3).Text($"Numer dokumentu: {invoice.InvoiceNumber}")
                        .FontSize(11)
                        .SemiBold();

                    if (!string.IsNullOrWhiteSpace(invoice.KsefNumber))
                    {
                        left.Item().Text($"Numer KSeF: {invoice.KsefNumber}")
                            .FontSize(8.5f)
                            .FontColor(Colors.Grey.Darken2);
                    }
                });

                row.ConstantItem(165).AlignRight().Column(right =>
                {
                    right.Item().AlignRight().Text($"Źródło: {FormatIngestionSource(invoice.IngestionSource)}")
                        .FontSize(9)
                        .FontColor(Colors.Grey.Darken2);
                    right.Item().PaddingTop(2).AlignRight().Text($"Status: {FormatPaymentStatus(invoice.PaymentStatus)}")
                        .FontSize(9.5f)
                        .SemiBold()
                        .FontColor(ResolveStatusColor(invoice.PaymentStatus));
                });
            });

            col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Grey.Lighten1);
        });
    }

    private static void ComposeContent(IContainer container, InvoiceDetailDto invoice)
    {
        container.Column(col =>
        {
            col.Spacing(14);

            // Two-column metadata block
            col.Item().Row(row =>
            {
                row.RelativeItem()
                    .Border(1)
                    .BorderColor(Colors.Grey.Lighten2)
                    .Background(Colors.Grey.Lighten5)
                    .Padding(10)
                    .Column(left =>
                    {
                        left.Spacing(3);
                        left.Item().Text("Dane kontrahenta i klasyfikacja").FontSize(10).SemiBold().FontColor(Colors.Blue.Darken3);
                        left.Item().Text($"Kontrahent: {invoice.SupplierName}");
                        left.Item().Text($"NIP sprzedawcy: {invoice.SupplierNip ?? "Brak (dokument bez NIP)"}");

                        if (!string.IsNullOrWhiteSpace(invoice.BuyerNip))
                        {
                            left.Item().Text($"NIP nabywcy: {invoice.BuyerNip}");
                        }

                        left.Item().Text($"Kategoria kosztowa: {invoice.CategoryName}");
                    });

                row.ConstantItem(12);

                row.RelativeItem()
                    .Border(1)
                    .BorderColor(Colors.Grey.Lighten2)
                    .Background(Colors.Grey.Lighten5)
                    .Padding(10)
                    .Column(right =>
                    {
                        right.Spacing(3);
                        right.Item().Text("Daty i płatność").FontSize(10).SemiBold().FontColor(Colors.Blue.Darken3);
                        right.Item().Text($"Data wystawienia: {invoice.IssueDate:yyyy-MM-dd}");

                        if (invoice.SaleDate.HasValue)
                        {
                            right.Item().Text($"Data sprzedaży: {invoice.SaleDate.Value:yyyy-MM-dd}");
                        }

                        var dueLabel = invoice.IsDueDateEstimated
                            ? $"{invoice.DueDate:yyyy-MM-dd} (szacowany)"
                            : $"{invoice.DueDate:yyyy-MM-dd}";
                        right.Item().Text($"Termin płatności: {dueLabel}");
                        right.Item().Text($"Forma płatności: {FormatPaymentMethod(invoice.PaymentMethod)}");
                        right.Item().Text($"Waluta: {invoice.Currency}");
                    });
            });

            // Line items table if present
            if (invoice.Lines.Count > 0)
            {
                col.Item().Column(section =>
                {
                    section.Spacing(6);
                    section.Item().Text($"Pozycje dokumentu ({invoice.Lines.Count})")
                        .FontSize(10.5f)
                        .SemiBold()
                        .FontColor(Colors.Blue.Darken3);

                    section.Item().Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(26);
                            columns.RelativeColumn(3.2f);
                            columns.ConstantColumn(36);
                            columns.ConstantColumn(48);
                            columns.ConstantColumn(64);
                            columns.ConstantColumn(66);
                            columns.ConstantColumn(36);
                            columns.ConstantColumn(66);
                        });

                        table.Header(header =>
                        {
                            HeaderCell(header.Cell(), "Lp.");
                            HeaderCell(header.Cell(), "Nazwa produktu / usługi");
                            HeaderCell(header.Cell(), "J.m.");
                            HeaderCell(header.Cell(), "Ilość", alignRight: true);
                            HeaderCell(header.Cell(), "Cena netto", alignRight: true);
                            HeaderCell(header.Cell(), "Wartość netto", alignRight: true);
                            HeaderCell(header.Cell(), "VAT", alignRight: true);
                            HeaderCell(header.Cell(), "Brutto", alignRight: true);
                        });

                        foreach (var line in invoice.Lines)
                        {
                            DataCell(table.Cell(), line.LineNumber.ToString(CultureInfo.InvariantCulture));
                            DataCell(table.Cell(), line.ProductName);
                            DataCell(table.Cell(), line.UnitOfMeasure);
                            DataCell(table.Cell(), line.Quantity.ToString("0.###", PolishCulture), alignRight: true);
                            DataCell(table.Cell(), line.UnitNetPrice.ToString("N2", PolishCulture), alignRight: true);
                            DataCell(table.Cell(), line.NetAmount.ToString("N2", PolishCulture), alignRight: true);
                            DataCell(table.Cell(), line.VatRateCode, alignRight: true);
                            DataCell(table.Cell(), line.GrossAmount.ToString("N2", PolishCulture), alignRight: true);
                        }
                    });
                });
            }

            // Summary totals block
            col.Item().AlignRight().Width(260)
                .Border(1)
                .BorderColor(Colors.Grey.Lighten1)
                .Background(Colors.Grey.Lighten5)
                .Padding(10)
                .Column(totals =>
                {
                    totals.Spacing(4);
                    totals.Item().Text("Podsumowanie kwot").FontSize(10).SemiBold().FontColor(Colors.Blue.Darken3);

                    TotalRow(totals.Item(), "Wartość netto:", $"{invoice.TotalNet.ToString("N2", PolishCulture)} {invoice.Currency}");
                    TotalRow(totals.Item(), "Kwota VAT:", $"{invoice.TotalVat.ToString("N2", PolishCulture)} {invoice.Currency}");
                    TotalRow(totals.Item(), "Wartość brutto:", $"{invoice.TotalGross.ToString("N2", PolishCulture)} {invoice.Currency}", bold: true);

                    totals.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);

                    TotalRow(totals.Item(), "Zapłacono:", $"{invoice.PaidAmount.ToString("N2", PolishCulture)} {invoice.Currency}");
                    TotalRow(totals.Item(), "Pozostało:", $"{invoice.RemainingAmount.ToString("N2", PolishCulture)} {invoice.Currency}", bold: true);
                });

            if (!string.IsNullOrWhiteSpace(invoice.AttachmentFileName))
            {
                col.Item().Text($"Załącznik źródłowy: {invoice.AttachmentFileName}")
                    .FontSize(8.5f)
                    .FontColor(Colors.Grey.Darken2);
            }
        });
    }

    private static void ComposeFooter(IContainer container)
    {
        container.Column(col =>
        {
            col.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Lighten1);
            col.Item().PaddingTop(4).AlignCenter().Text(text =>
            {
                text.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                text.Span($"Wygenerowano w systemie Profitics: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC   |   Strona ");
                text.CurrentPageNumber();
                text.Span(" z ");
                text.TotalPages();
            });
        });
    }

    private static void HeaderCell(IContainer cell, string text, bool alignRight = false)
    {
        var styled = cell
            .Background(Colors.Blue.Lighten5)
            .BorderBottom(1)
            .BorderColor(Colors.Blue.Lighten2)
            .PaddingVertical(5)
            .PaddingHorizontal(4);

        if (alignRight)
        {
            styled.AlignRight().Text(text).FontSize(8.5f).SemiBold();
        }
        else
        {
            styled.Text(text).FontSize(8.5f).SemiBold();
        }
    }

    private static void DataCell(IContainer cell, string text, bool alignRight = false)
    {
        var styled = cell
            .BorderBottom(0.5f)
            .BorderColor(Colors.Grey.Lighten2)
            .PaddingVertical(4)
            .PaddingHorizontal(4);

        if (alignRight)
        {
            styled.AlignRight().Text(text).FontSize(8.5f);
        }
        else
        {
            styled.Text(text).FontSize(8.5f);
        }
    }

    private static void TotalRow(IContainer container, string label, string value, bool bold = false)
    {
        container.Row(row =>
        {
            row.RelativeItem().Text(text =>
            {
                var span = text.Span(label);
                if (bold)
                {
                    span.SemiBold();
                }
            });

            row.AutoItem().AlignRight().Text(text =>
            {
                var span = text.Span(value);
                if (bold)
                {
                    span.Bold();
                }
            });
        });
    }

    private static string ResolveStatusColor(PaymentStatus status) => status switch
    {
        PaymentStatus.Paid => Colors.Green.Darken2,
        PaymentStatus.Overdue => Colors.Red.Darken2,
        PaymentStatus.PartiallyPaid => Colors.Orange.Darken2,
        _ => Colors.Grey.Darken3
    };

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
        null => "Nie określono",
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
