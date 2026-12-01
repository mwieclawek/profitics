using FluentAssertions;
using Profitics.Domain.Common;
using Profitics.Domain.ValueObjects;
using Xunit;

namespace Profitics.UnitTests.Domain;

public sealed class NipTests
{
    [Theory]
    [InlineData("PL 999-000-0014", "9990000014")]
    [InlineData("pl9990000014", "9990000014")]
    [InlineData("9990000020", "9990000020")]
    [InlineData("999-000-0037", "9990000037")]
    [InlineData("9990000043", "9990000043")]
    [InlineData("9990000066", "9990000066")]
    [InlineData("9990000072", "9990000072")]
    [InlineData("9990000089", "9990000089")]
    public void Create_WithValidNipAndOptionalFormatting_ShouldNormalizeAndSucceed(
        string rawNip,
        string expectedNormalized)
    {
        // Act
        var result = Nip.Create(rawNip);

        // Assert - UT-DOM-01
        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(expectedNormalized);
        result.Value.ToString().Should().Be(expectedNormalized);
    }

    [Fact]
    public void Create_WhenModulo11ControlDigitEqualsTen_ShouldReturnInvalidChecksumFailure()
    {
        // Arrange - UT-DOM-02: 9990000050 has weighted sum 197, 197 mod 11 == 10
        const string mod11Equals10Nip = "9990000050";

        // Act
        var result = Nip.Create(mod11Equals10Nip);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Nip.InvalidChecksum");
        result.Error.Type.Should().Be(ErrorType.Validation);
    }

    [Theory]
    [InlineData(null, "Nip.Empty")]
    [InlineData("", "Nip.Empty")]
    [InlineData("   ", "Nip.Empty")]
    [InlineData("12345", "Nip.InvalidFormat")]
    [InlineData("99900000140", "Nip.InvalidFormat")]
    [InlineData("999000001A", "Nip.InvalidFormat")]
    [InlineData("9990000015", "Nip.InvalidChecksum")]
    public void Create_WithInvalidFormatOrChecksum_ShouldReturnFailure(
        string? rawNip,
        string expectedErrorCode)
    {
        // Act - UT-DOM-03
        var result = Nip.Create(rawNip);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(expectedErrorCode);
        result.Error.Type.Should().Be(ErrorType.Validation);
    }
}
