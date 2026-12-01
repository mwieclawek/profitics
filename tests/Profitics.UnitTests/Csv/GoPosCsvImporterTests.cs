using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Csv;
using Xunit;

namespace Profitics.UnitTests.Csv;

public sealed class GoPosCsvImporterTests
{
    private readonly GoPosCsvImporter _sut = new();

    static GoPosCsvImporterTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Fact]
    public void Parse_Real10ColumnGoPosCsv_ShouldParseSingleDigitDatesFractionalQtyIntegersAndNegativeProfit()
    {
        // Arrange - UT-CSV-01: exact 4-row GoPOS 10-column product sales export
        const string csvContent =
            "Data utworzenia,Numer rachunku,Produkt,\"Ilość sprzedanych\",\"Wartość sprzedaży\",\"Wartość sprzedaży netto\",\"Wartość zniżek\",\"Wartość bez zniżek\",\"Zysk\",\"Koszt\"\r\n" +
            "\"27.08.2026\",\"00132\",\"Kawa z mlekiem\",\"2\",\"26\",\"21,14\",\"0,00\",\"26\",\"18,02\",\"3,12\"\r\n" +
            "\"3.09.2026\",\"001114\",\"Karafka wody.\",\"0,5\",\"8\",\"6,50\",\"0,00\",\"8\",\"6,50\",\"0,00\"\r\n" +
            "\"28.08.2026\",\"00137\",\"Danie obiadowe\",\"2\",\"0,00\",\"0,00\",\"66\",\"66\",\"-12,22\",\"12,22\"\r\n" +
            "\"29.11.2026\",\"0011189\",\"Napiwek\",\"1\",\"9\",\"9\",\"0,00\",\"9\",\"9\",\"0,00\"\r\n";

        var csvBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(csvContent);
        var expectedHash = Convert.ToHexString(SHA256.HashData(csvBytes)).ToLowerInvariant();

        // Act
        var result = _sut.Parse(csvBytes);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var parsed = result.Value;
        parsed.CsvSha256Hash.Should().Be(expectedHash);
        parsed.DateFrom.Should().Be(new DateOnly(2026, 8, 27));
        parsed.DateTo.Should().Be(new DateOnly(2026, 11, 29));
        parsed.Rows.Should().HaveCount(4);

        var row0 = parsed.Rows[0];
        row0.SaleDate.Should().Be(new DateOnly(2026, 8, 27));
        row0.ReceiptNumber.Should().Be("00132");
        row0.ProductName.Should().Be("Kawa z mlekiem");
        row0.NormalizedProductName.Should().Be("KAWA Z MLEKIEM");
        row0.Quantity.Should().Be(2m);
        row0.GrossSales.Should().Be(26.00m);
        row0.NetSales.Should().Be(21.14m);
        row0.DiscountAmount.Should().Be(0.00m);
        row0.GrossWithoutDiscount.Should().Be(26.00m);
        row0.PosProfit.Should().Be(18.02m);
        row0.TheoreticalCost.Should().Be(3.12m);
        row0.ExplicitCsvCategory.Should().BeNull();

        var row1 = parsed.Rows[1];
        row1.SaleDate.Should().Be(new DateOnly(2026, 9, 3));
        row1.ReceiptNumber.Should().Be("001114");
        row1.ProductName.Should().Be("Karafka wody");
        row1.NormalizedProductName.Should().Be("KARAFKA WODY");
        row1.Quantity.Should().Be(0.5m);
        row1.GrossSales.Should().Be(8.00m);
        row1.NetSales.Should().Be(6.50m);
        row1.PosProfit.Should().Be(6.50m);
        row1.TheoreticalCost.Should().Be(0.00m);

        var row2 = parsed.Rows[2];
        row2.SaleDate.Should().Be(new DateOnly(2026, 8, 28));
        row2.ReceiptNumber.Should().Be("00137");
        row2.ProductName.Should().Be("Danie obiadowe");
        row2.Quantity.Should().Be(2m);
        row2.GrossSales.Should().Be(0.00m);
        row2.NetSales.Should().Be(0.00m);
        row2.DiscountAmount.Should().Be(66.00m);
        row2.GrossWithoutDiscount.Should().Be(66.00m);
        row2.PosProfit.Should().Be(-12.22m);
        row2.TheoreticalCost.Should().Be(12.22m);

        var row3 = parsed.Rows[3];
        row3.SaleDate.Should().Be(new DateOnly(2026, 11, 29));
        row3.ReceiptNumber.Should().Be("0011189");
        row3.ProductName.Should().Be("Napiwek");
        row3.NormalizedProductName.Should().Be("NAPIWEK");
        row3.Quantity.Should().Be(1m);
        row3.GrossSales.Should().Be(9.00m);
        row3.NetSales.Should().Be(9.00m);
        row3.PosProfit.Should().Be(9.00m);
    }

    [Fact]
    public void Parse_ProductNameNormalizationAndInBatchDuplicates_ShouldNormalizeAndAggregate()
    {
        // Arrange - UT-CSV-02
        const string csvContent =
            "Data utworzenia,Numer rachunku,Produkt,\"Ilość sprzedanych\",\"Wartość sprzedaży\",\"Wartość sprzedaży netto\",\"Wartość zniżek\",\"Wartość bez zniżek\",\"Zysk\",\"Koszt\"\r\n" +
            "\"3.09.2026\",\"001114\",\"Karafka wody.\",\"0,5\",\"8,00\",\"6,50\",\"0,00\",\"8,00\",\"6,50\",\"0,00\"\r\n" +
            "\"3.09.2026\",\"001114\",\"Karafka  wody\",\"1,25\",\"20,00\",\"16,25\",\"0,00\",\"20,00\",\"16,25\",\"0,00\"\r\n" +
            "\"3.09.2026\",\"001115\",\"b/a  piwo\",\"1\",\"15,00\",\"12,20\",\"1,00\",\"16,00\",\"9,00\",\"3,20\"\r\n";

        var csvBytes = Encoding.UTF8.GetBytes(csvContent);

        // Act
        var result = _sut.Parse(csvBytes);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Rows.Should().HaveCount(2);

        var mergedWater = result.Value.Rows[0];
        mergedWater.ProductName.Should().Be("Karafka wody");
        mergedWater.NormalizedProductName.Should().Be("KARAFKA WODY");
        mergedWater.Quantity.Should().Be(1.75m);
        mergedWater.GrossSales.Should().Be(28.00m);
        mergedWater.NetSales.Should().Be(22.75m);
        mergedWater.GrossWithoutDiscount.Should().Be(28.00m);
        mergedWater.PosProfit.Should().Be(22.75m);

        var beer = result.Value.Rows[1];
        beer.ProductName.Should().Be("b/a piwo");
        beer.NormalizedProductName.Should().Be("B/A PIWO");
    }

    [Fact]
    public void Parse_Windows1250EncodedWithSemicolonDelimiter_ShouldDecodePolishDiacriticsWithoutMojibake()
    {
        // Arrange - UT-CSV-03
        const string csvContent =
            "Data utworzenia;Numer rachunku;Produkt;Ilość sprzedanych;Wartość sprzedaży;Wartość sprzedaży netto;Wartość zniżek;Wartość bez zniżek;Zysk;Koszt\r\n" +
            "2026-10-14;R-77;Żurek staropolski z kiełbasą;1,5;48,00;44,44;0,00;48,00;30,44;14,00\r\n" +
            "2026-10-14;R-78;Łosoś świeży;1;1\u00A0234,50;1\u00A0143.06;0,00;1\u00A0234,50;700,00;443,06\r\n";

        var cp1250Bytes = Encoding.GetEncoding(1250).GetBytes(csvContent);

        // Act
        var result = _sut.Parse(cp1250Bytes);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Rows.Should().HaveCount(2);

        var first = result.Value.Rows[0];
        first.SaleDate.Should().Be(new DateOnly(2026, 10, 14));
        first.ProductName.Should().Be("Żurek staropolski z kiełbasą");
        first.NormalizedProductName.Should().Be("ŻUREK STAROPOLSKI Z KIEŁBASĄ");
        first.Quantity.Should().Be(1.5m);
        first.NetSales.Should().Be(44.44m);

        var second = result.Value.Rows[1];
        second.ProductName.Should().Be("Łosoś świeży");
        second.GrossSales.Should().Be(1234.50m);
        second.NetSales.Should().Be(1143.06m);
    }

    [Fact]
    public void Parse_Utf8WithBomAndSlashDateFormat_ShouldStripBomAndParseDates()
    {
        // Arrange
        const string csvContent =
            "Data,Produkt,Netto\r\n" +
            "2026/09/03,Kawa z mlekiem,\"12,50\"\r\n";

        var utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var preamble = utf8WithBom.GetPreamble();
        var body = utf8WithBom.GetBytes(csvContent);
        var bytes = preamble.Concat(body).ToArray();

        // Act
        var result = _sut.Parse(bytes);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var row = result.Value.Rows.Should().ContainSingle().Subject;
        row.SaleDate.Should().Be(new DateOnly(2026, 9, 3));
        row.ReceiptNumber.Should().Be("SUMMARY");
        row.Quantity.Should().Be(1m);
        row.NetSales.Should().Be(12.50m);
        row.GrossSales.Should().Be(12.50m);
    }

    [Theory]
    [InlineData("Kuchnia", SalesCategory.Kitchen)]
    [InlineData("Food", SalesCategory.Kitchen)]
    [InlineData("Jedzenie", SalesCategory.Kitchen)]
    [InlineData("Bar", SalesCategory.Bar)]
    [InlineData("Napoje", SalesCategory.Bar)]
    [InlineData("Alkohole", SalesCategory.Bar)]
    [InlineData("Opakowania", SalesCategory.Packaging)]
    [InlineData("Packaging", SalesCategory.Packaging)]
    [InlineData("Wykluczone", SalesCategory.Excluded)]
    [InlineData("Excluded", SalesCategory.Excluded)]
    [InlineData("Napiwek", SalesCategory.Excluded)]
    public void Parse_WithOptionalKategoriaColumn_ShouldMapExplicitSalesCategory(
        string rawCategory,
        SalesCategory expectedCategory)
    {
        // Arrange - UT-CSV-04 (CSV column mapping aspect)
        var csvContent =
            "Data utworzenia,Numer rachunku,Produkt,Wartość sprzedaży netto,Kategoria\r\n" +
            $"\"27.08.2026\",\"00100\",\"Pozycja testowa\",\"10,00\",\"{rawCategory}\"\r\n";

        // Act
        var result = _sut.Parse(Encoding.UTF8.GetBytes(csvContent));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Rows.Should().ContainSingle()
            .Which.ExplicitCsvCategory.Should().Be(expectedCategory);
    }

    [Fact]
    public void Parse_WithCustomColumnMappingOverrides_ShouldLocateCustomColumns()
    {
        // Arrange
        const string csvContent =
            "Dzien_Raportu;Nr_Paragonu;Pozycja_Menu;Ilosc_Szt;Kwota_Netto;Typ_Grupy\r\n" +
            "03-09-2026;P-99;Burger klasyczny;2;80,00;Kuchnia\r\n";

        var mapping = new GoPosColumnMapping(
            SaleDateColumn: "Dzien_Raportu",
            ReceiptNumberColumn: "Nr_Paragonu",
            ProductNameColumn: "Pozycja_Menu",
            QuantityColumn: "Ilosc_Szt",
            NetSalesColumn: "Kwota_Netto",
            SalesCategoryColumn: "Typ_Grupy");

        // Act
        var result = _sut.Parse(Encoding.UTF8.GetBytes(csvContent), mapping);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var row = result.Value.Rows.Should().ContainSingle().Subject;
        row.SaleDate.Should().Be(new DateOnly(2026, 9, 3));
        row.ReceiptNumber.Should().Be("P-99");
        row.ProductName.Should().Be("Burger klasyczny");
        row.Quantity.Should().Be(2m);
        row.NetSales.Should().Be(80.00m);
        row.ExplicitCsvCategory.Should().Be(SalesCategory.Kitchen);
    }

    [Theory]
    [InlineData("Numer rachunku,Produkt,\"Wartość sprzedaży\"\r\n\"001\",\"Kawa\",\"10,00\"\r\n", "SaleDate")]
    [InlineData("Data utworzenia,Numer rachunku,\"Wartość sprzedaży netto\"\r\n\"27.08.2026\",\"001\",\"10,00\"\r\n", "ProductName")]
    [InlineData("Data utworzenia,Numer rachunku,Produkt,\"Wartość sprzedaży\"\r\n\"27.08.2026\",\"001\",\"Kawa\",\"10,00\"\r\n", "NetSales")]
    public void Parse_MissingRequiredColumn_ShouldReturnMissingRequiredColumnFailure(
        string csvContent,
        string expectedColumnName)
    {
        // Arrange - UT-CSV-05
        var csvBytes = Encoding.UTF8.GetBytes(csvContent);

        // Act
        var result = _sut.Parse(csvBytes);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesCsv.MissingRequiredColumn");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.Message.Should().Contain(expectedColumnName);
    }

    [Fact]
    public void Parse_EmptyOrHeaderOnlyCsv_ShouldReturnEmptyFileFailure()
    {
        // Arrange
        var headerOnly = Encoding.UTF8.GetBytes("Data utworzenia,Produkt,Wartość sprzedaży netto\r\n");

        // Act
        var emptyResult = _sut.Parse(Array.Empty<byte>());
        var headerOnlyResult = _sut.Parse(headerOnly);

        // Assert
        emptyResult.IsFailure.Should().BeTrue();
        emptyResult.Error.Code.Should().Be("SalesCsv.EmptyFile");

        headerOnlyResult.IsFailure.Should().BeTrue();
        headerOnlyResult.Error.Code.Should().Be("SalesCsv.EmptyFile");
    }

    [Fact]
    public void Parse_InvalidDateOrNumericValue_ShouldReturnInvalidRowFailure()
    {
        // Arrange
        const string badDateCsv =
            "Data utworzenia,Produkt,Wartość sprzedaży netto\r\n" +
            "not-a-date,Kawa z mlekiem,\"21,14\"\r\n";

        const string badNumberCsv =
            "Data utworzenia,Produkt,Wartość sprzedaży netto\r\n" +
            "27.08.2026,Kawa z mlekiem,abc\r\n";

        // Act
        var dateResult = _sut.Parse(Encoding.UTF8.GetBytes(badDateCsv));
        var numberResult = _sut.Parse(Encoding.UTF8.GetBytes(badNumberCsv));

        // Assert
        dateResult.IsFailure.Should().BeTrue();
        dateResult.Error.Code.Should().Be("SalesCsv.InvalidRow");

        numberResult.IsFailure.Should().BeTrue();
        numberResult.Error.Code.Should().Be("SalesCsv.InvalidRow");
    }
}
