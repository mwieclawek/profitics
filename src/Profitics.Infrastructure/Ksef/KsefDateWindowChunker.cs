namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Splits arbitrary UTC date ranges into chronological windows of at most 30 days
/// to satisfy KSeF API 2.0 metadata query window limits.
/// </summary>
public static class KsefDateWindowChunker
{
    public const int DefaultMaxDaysPerChunk = 30;

    public static IReadOnlyList<(DateTime FromUtc, DateTime ToUtc)> Split(
        DateTime fromUtc,
        DateTime toUtc,
        int maxDaysPerChunk = DefaultMaxDaysPerChunk)
    {
        if (maxDaysPerChunk <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDaysPerChunk), "Max days per chunk must be positive.");
        }

        var normalizedFrom = DateTime.SpecifyKind(fromUtc.ToUniversalTime(), DateTimeKind.Utc);
        var normalizedTo = DateTime.SpecifyKind(toUtc.ToUniversalTime(), DateTimeKind.Utc);

        if (normalizedFrom >= normalizedTo)
        {
            return Array.Empty<(DateTime FromUtc, DateTime ToUtc)>();
        }

        var maxSpan = TimeSpan.FromDays(maxDaysPerChunk);
        var chunks = new List<(DateTime FromUtc, DateTime ToUtc)>();
        var cursor = normalizedFrom;

        while (cursor < normalizedTo)
        {
            var next = cursor.Add(maxSpan);
            if (next > normalizedTo)
            {
                next = normalizedTo;
            }

            chunks.Add((cursor, next));
            cursor = next;
        }

        return chunks;
    }
}
