using FluentAssertions;
using Profitics.Domain.Common;
using Xunit;

namespace Profitics.UnitTests.Domain;

public sealed class ProductNameNormalizerTests
{
    [Theory]
    [InlineData("  Filet   z Łososia  Świeży ", "Filet z Łososia Świeży", "FILET Z ŁOSOSIA ŚWIEŻY")]
    [InlineData("Karafka wody.", "Karafka wody", "KARAFKA WODY")]
    [InlineData("b/a  piwo", "b/a piwo", "B/A PIWO")]
    [InlineData("  Masło   ekstra 82%.. ", "Masło ekstra 82%", "MASŁO EKSTRA 82%")]
    [InlineData("", "", "")]
    [InlineData("   ", "", "")]
    [InlineData(null, "", "")]
    public void Normalize_ShouldCleanDisplayAndProduceCanonicalUppercaseKey(
        string? rawName,
        string expectedDisplay,
        string expectedKey)
    {
        // Act - UT-DOM-10 & GoPOS normalization rules
        var display = ProductNameNormalizer.NormalizeDisplay(rawName);
        var key = ProductNameNormalizer.NormalizeKey(rawName);

        // Assert
        display.Should().Be(expectedDisplay);
        key.Should().Be(expectedKey);
    }
}
