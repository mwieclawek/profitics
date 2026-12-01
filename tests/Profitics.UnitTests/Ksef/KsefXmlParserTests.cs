using System.Text;
using FluentAssertions;
using Profitics.Domain.Common;
using Profitics.Infrastructure.Ksef;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefXmlParserTests
{
    private readonly KsefXmlParser _sut = new();

    [Fact]
    public void Parse_ValidFa2Invoice_ExtractsHeaderTotalsDueDateAndLines()
    {
        // UT-KSEF-01
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Faktura xmlns="http://crd.gov.pl/wzor/2023/06/29/12648/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (2)" wersjaSchemy="1-0E">FA</KodFormularza>
                <NumerKSeF>9990000014-20261015-ABCDEF123456-01</NumerKSeF>
              </Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne>
                  <NIP>PL 999-000-0014</NIP>
                  <Nazwa>GastroHurt Sp. z o.o. - DEMO</Nazwa>
                </DaneIdentyfikacyjne>
              </Podmiot1>
              <Podmiot2>
                <DaneIdentyfikacyjne>
                  <NIP>9990000089</NIP>
                  <Nazwa>Bistro Pod Złotą Choinką Sp. z o.o. - DEMO</Nazwa>
                </DaneIdentyfikacyjne>
              </Podmiot2>
              <Fa>
                <KodWaluty>pln</KodWaluty>
                <P_1>2026-10-15</P_1>
                <P_2>FV/2026/10/0042</P_2>
                <P_6>2026-10-14</P_6>
                <P_13_1>1000.00</P_13_1>
                <P_14_1>230.00</P_14_1>
                <P_13_2>500.00</P_13_2>
                <P_14_2>40.00</P_14_2>
                <P_15>1770.00</P_15>
                <FaWiersz>
                  <NrWierszaFa>1</NrWierszaFa>
                  <P_7>Filet z łososia świeży</P_7>
                  <P_8A>KG</P_8A>
                  <P_8B>10.0000</P_8B>
                  <P_9A>100.0000</P_9A>
                  <P_11>1000.00</P_11>
                  <P_12>23</P_12>
                </FaWiersz>
                <FaWiersz>
                  <NrWierszaFa>2</NrWierszaFa>
                  <P_7>Masło ekstra 82%</P_7>
                  <P_8A>op.</P_8A>
                  <P_8B>25</P_8B>
                  <P_9A>20.00</P_9A>
                  <P_11>500.00</P_11>
                  <P_12>8</P_12>
                </FaWiersz>
                <Platnosc>
                  <TerminPlatnosci>
                    <Termin>2026-10-29</Termin>
                  </TerminPlatnosci>
                </Platnosc>
              </Fa>
            </Faktura>
            """;

        var bytes = Encoding.UTF8.GetBytes(xml);

        var result = _sut.Parse(bytes);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;
        dto.SchemaVersion.Should().Be("FA (2)");
        dto.KsefNumber.Should().Be("9990000014-20261015-ABCDEF123456-01");
        dto.XmlSha256Hash.Should().HaveLength(64).And.MatchRegex("^[0-9a-f]{64}$");
        dto.SupplierNip.Should().Be("9990000014");
        dto.SupplierName.Should().Be("GastroHurt Sp. z o.o. - DEMO");
        dto.BuyerNip.Should().Be("9990000089");
        dto.Currency.Should().Be("PLN");
        dto.IssueDate.Should().Be(new DateOnly(2026, 10, 15));
        dto.SaleDate.Should().Be(new DateOnly(2026, 10, 14));
        dto.DueDate.Should().Be(new DateOnly(2026, 10, 29));
        dto.IsDueDateEstimated.Should().BeFalse();
        dto.IsInitiallyPaid.Should().BeFalse();
        dto.InvoiceNumber.Should().Be("FV/2026/10/0042");
        dto.TotalNet.Should().Be(1500.00m);
        dto.TotalVat.Should().Be(270.00m);
        dto.TotalGross.Should().Be(1770.00m);

        dto.Lines.Should().HaveCount(2);
        dto.Lines[0].LineNumber.Should().Be(1);
        dto.Lines[0].ProductName.Should().Be("Filet z łososia świeży");
        dto.Lines[0].UnitOfMeasure.Should().Be("kg");
        dto.Lines[0].Quantity.Should().Be(10.0000m);
        dto.Lines[0].UnitNetPrice.Should().Be(100.0000m);
        dto.Lines[0].NetAmount.Should().Be(1000.00m);
        dto.Lines[0].VatRateCode.Should().Be("23");
        dto.Lines[0].VatAmount.Should().Be(230.00m);
        dto.Lines[0].GrossAmount.Should().Be(1230.00m);

        dto.Lines[1].VatAmount.Should().Be(40.00m);
        dto.Lines[1].GrossAmount.Should().Be(540.00m);
    }

    [Theory]
    [InlineData("<TerminOpis>21 dni</TerminOpis>")]
    [InlineData("<TerminOpis><Ilosc>21</Ilosc><Jednostka>dni</Jednostka></TerminOpis>")]
    public void Parse_ValidFa3InvoiceWithTerminOpis_ComputesDueDateFromIssueDate(string terminOpisXml)
    {
        // UT-KSEF-02
        var xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Faktura xmlns="http://crd.gov.pl/wzor/2025/06/25/13775/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (3)" wersjaSchemy="1-0E">FA</KodFormularza>
              </Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne>
                  <NIP>9990000020</NIP>
                  <PelnaNazwa>Browar i Alkohole Polskie S.A. - DEMO</PelnaNazwa>
                </DaneIdentyfikacyjne>
              </Podmiot1>
              <Podmiot2>
                <DaneIdentyfikacyjne>
                  <NIP>9990000089</NIP>
                  <BrakID>1</BrakID>
                </DaneIdentyfikacyjne>
              </Podmiot2>
              <Fa>
                <KodWaluty>PLN</KodWaluty>
                <P_1>2026-10-01</P_1>
                <P_2>FA3/2026/001</P_2>
                <OkresFa>
                  <P_6_Od>2026-09-01</P_6_Od>
                  <P_6_Do>2026-09-30</P_6_Do>
                </OkresFa>
                <P_13_1>200.00</P_13_1>
                <P_14_1>46.00</P_14_1>
                <P_15>246.00</P_15>
                <FaWiersz>
                  <P_7>Piwo rzemieślnicze IPA 30L</P_7>
                  <P_8A>keg</P_8A>
                  <P_8B>1</P_8B>
                  <P_9A>200.00</P_9A>
                  <P_11>200.00</P_11>
                  <P_12>23</P_12>
                </FaWiersz>
                <Platnosc>
                  <TerminPlatnosci>
                    {terminOpisXml}
                  </TerminPlatnosci>
                </Platnosc>
              </Fa>
            </Faktura>
            """;

        var result = _sut.Parse(Encoding.UTF8.GetBytes(xml), explicitKsefNumber: "9990000020-20261001-112233445566-02");

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;
        dto.SchemaVersion.Should().Be("FA (3)");
        dto.KsefNumber.Should().Be("9990000020-20261001-112233445566-02");
        dto.SupplierName.Should().Be("Browar i Alkohole Polskie S.A. - DEMO");
        dto.BuyerNip.Should().BeNull();
        dto.SaleDate.Should().Be(new DateOnly(2026, 9, 30));
        dto.DueDate.Should().Be(new DateOnly(2026, 10, 22));
        dto.IsDueDateEstimated.Should().BeFalse();
        dto.Lines.Should().ContainSingle();
        dto.Lines[0].LineNumber.Should().Be(1);
    }

    [Fact]
    public void Parse_MissingTerminPlatnosciAndUnpaid_Uses14DayFallbackAndMarksEstimated()
    {
        // UT-KSEF-03
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Faktura xmlns="http://crd.gov.pl/wzor/2023/06/29/12648/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (2)">FA</KodFormularza>
              </Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne>
                  <NIP>9990000037</NIP>
                  <Nazwa>EkoEnergia Dystrybucja Sp. z o.o. - DEMO</Nazwa>
                </DaneIdentyfikacyjne>
              </Podmiot1>
              <Fa>
                <P_1>2026-10-10</P_1>
                <P_2>EE/2026/10/19</P_2>
                <P_15>123.00</P_15>
                <FaWiersz>
                  <NrWierszaFa>1</NrWierszaFa>
                  <P_7>Energia elektryczna</P_7>
                  <P_11>100.00</P_11>
                  <P_12>23</P_12>
                </FaWiersz>
              </Fa>
            </Faktura>
            """;

        var result = _sut.Parse(Encoding.UTF8.GetBytes(xml));

        result.IsSuccess.Should().BeTrue();
        result.Value.DueDate.Should().Be(new DateOnly(2026, 10, 24));
        result.Value.IsDueDateEstimated.Should().BeTrue();
        result.Value.IsInitiallyPaid.Should().BeFalse();
        result.Value.TotalNet.Should().Be(100.00m);
        result.Value.TotalVat.Should().Be(23.00m);
    }

    [Fact]
    public void Parse_ZaplaconoOneWithDataZaplaty_MarksInitiallyPaidAndUsesPaidDate()
    {
        // UT-KSEF-04
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Faktura xmlns="http://crd.gov.pl/wzor/2023/06/29/12648/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (2)">FA</KodFormularza>
              </Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne>
                  <NIP>9990000066</NIP>
                  <Nazwa>CzystyLokal Opakowania i Chemia Sp. j. - DEMO</Nazwa>
                </DaneIdentyfikacyjne>
              </Podmiot1>
              <Fa>
                <P_1>2026-10-08</P_1>
                <P_2>CL/2026/99</P_2>
                <P_13_1>100.00</P_13_1>
                <P_14_1>23.00</P_14_1>
                <P_15>123.00</P_15>
                <FaWiersz>
                  <NrWierszaFa>1</NrWierszaFa>
                  <P_7>Rękawiczki nitrylowe</P_7>
                  <P_11>100.00</P_11>
                  <P_12>23</P_12>
                </FaWiersz>
                <Platnosc>
                  <Zaplacono>1</Zaplacono>
                  <DataZaplaty>2026-10-05</DataZaplaty>
                </Platnosc>
              </Fa>
            </Faktura>
            """;

        var result = _sut.Parse(Encoding.UTF8.GetBytes(xml));

        result.IsSuccess.Should().BeTrue();
        result.Value.IsInitiallyPaid.Should().BeTrue();
        result.Value.DueDate.Should().Be(new DateOnly(2026, 10, 5));
        result.Value.IsDueDateEstimated.Should().BeFalse();
    }

    [Fact]
    public void Parse_MissingP9A_DerivesUnitNetPriceFromP11AndP8B()
    {
        // UT-KSEF-05
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Faktura xmlns="http://crd.gov.pl/wzor/2023/06/29/12648/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (2)">FA</KodFormularza>
              </Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne>
                  <NIP>9990000072</NIP>
                  <Nazwa>Hurtownia Wielobranżowa MakroMix - DEMO</Nazwa>
                </DaneIdentyfikacyjne>
              </Podmiot1>
              <Fa>
                <P_1>2026-10-12</P_1>
                <P_2>MM/2026/15</P_2>
                <P_13_1>125.00</P_13_1>
                <P_14_1>28.75</P_14_1>
                <P_15>153.75</P_15>
                <FaWiersz>
                  <NrWierszaFa>1</NrWierszaFa>
                  <P_7>Kawa ziarnista Arabica 1kg</P_7>
                  <P_8A>op.</P_8A>
                  <P_8B>5</P_8B>
                  <P_11>125,00</P_11>
                  <P_12>23</P_12>
                </FaWiersz>
              </Fa>
            </Faktura>
            """;

        var result = _sut.Parse(Encoding.UTF8.GetBytes(xml));

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().ContainSingle();
        result.Value.Lines[0].NetAmount.Should().Be(125.00m);
        result.Value.Lines[0].UnitNetPrice.Should().Be(25.0000m);
    }

    [Fact]
    public void Parse_XxeDtdInjectionPayload_ReturnsSecurityViolation()
    {
        // UT-KSEF-06
        const string xxeXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE foo [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <Faktura xmlns="http://crd.gov.pl/wzor/2023/06/29/12648/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (2)">FA</KodFormularza>
              </Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne>
                  <NIP>9990000014</NIP>
                  <Nazwa>&xxe;</Nazwa>
                </DaneIdentyfikacyjne>
              </Podmiot1>
            </Faktura>
            """;

        var result = _sut.Parse(Encoding.UTF8.GetBytes(xxeXml));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KsefXml.SecurityViolation");
        result.Error.Type.Should().Be(ErrorType.Security);
    }

    [Theory]
    [InlineData("<Faktura><Unclosed>")]
    [InlineData("<?xml version=\"1.0\"?><Order><Id>123</Id></Order>")]
    public void Parse_MalformedOrNonFakturaXml_ReturnsInvalidStructureWithoutThrowing(string brokenXml)
    {
        // UT-KSEF-07
        var result = _sut.Parse(Encoding.UTF8.GetBytes(brokenXml));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KsefXml.InvalidStructure");
        result.Error.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public void Parse_UnsupportedSchemaVersion_ReturnsUnsupportedSchema()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Faktura xmlns="http://crd.gov.pl/wzor/2021/11/29/11089/">
              <Naglowek>
                <KodFormularza kodSystemowy="FA (1)">FA</KodFormularza>
              </Naglowek>
            </Faktura>
            """;

        var result = _sut.Parse(Encoding.UTF8.GetBytes(xml));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KsefXml.UnsupportedSchema");
    }

    [Fact]
    public void Parse_EmptyOrOversizedPayload_ReturnsExpectedInvoiceError()
    {
        var emptyResult = _sut.Parse(Array.Empty<byte>());
        emptyResult.IsFailure.Should().BeTrue();
        emptyResult.Error.Code.Should().Be("Invoice.EmptyFile");

        var oversized = new byte[(5 * 1024 * 1024) + 1];
        var largeResult = _sut.Parse(oversized);
        largeResult.IsFailure.Should().BeTrue();
        largeResult.Error.Code.Should().Be("Invoice.FileTooLarge");
    }
}
