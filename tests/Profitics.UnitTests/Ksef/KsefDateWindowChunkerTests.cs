using FluentAssertions;
using Profitics.Infrastructure.Ksef;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefDateWindowChunkerTests
{
    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-02")]
    public void Split_MultiMonthRange_ProducesChronological30DayChunks()
    {
        // UT-SYNC-01
        var fromUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var toUtc = new DateTime(2026, 4, 16, 0, 0, 0, DateTimeKind.Utc); // 105 days

        var chunks = KsefDateWindowChunker.Split(fromUtc, toUtc);

        chunks.Should().HaveCount(4);
        chunks[0].FromUtc.Should().Be(fromUtc);
        chunks[^1].ToUtc.Should().Be(toUtc);

        for (var i = 0; i < chunks.Count; i++)
        {
            (chunks[i].ToUtc - chunks[i].FromUtc).Should().BeLessOrEqualTo(TimeSpan.FromDays(30));
            (chunks[i].ToUtc - chunks[i].FromUtc).Should().BeGreaterThan(TimeSpan.Zero);

            if (i > 0)
            {
                chunks[i].FromUtc.Should().Be(chunks[i - 1].ToUtc);
            }
        }
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-02")]
    public void Split_InvalidOrEmptyRange_ReturnsEmpty()
    {
        var point = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        KsefDateWindowChunker.Split(point, point).Should().BeEmpty();
        KsefDateWindowChunker.Split(point.AddDays(1), point).Should().BeEmpty();
    }
}
