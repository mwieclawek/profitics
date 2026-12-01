using System.Text.RegularExpressions;

namespace Profitics.Domain.Common;

/// <summary>
/// Normalizes product names from KSeF XML lines and GoPOS CSV exports so minor formatting
/// inconsistencies (trailing dots, double spaces, mixed casing) do not fragment analytics or keys.
/// </summary>
public static partial class ProductNameNormalizer
{
    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiWhitespaceRegex();

    /// <summary>
    /// Cleans display text by trimming outer whitespace, collapsing internal whitespace runs,
    /// and stripping trailing punctuation periods (e.g. "Karafka wody." -> "Karafka wody").
    /// </summary>
    public static string NormalizeDisplay(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var collapsed = MultiWhitespaceRegex().Replace(rawName.Trim(), " ");
        var withoutTrailingDots = collapsed.TrimEnd('.').TrimEnd();
        return string.IsNullOrWhiteSpace(withoutTrailingDots) ? collapsed : withoutTrailingDots;
    }

    /// <summary>
    /// Produces an invariant uppercase canonical key for deterministic LAG() partitioning
    /// and idempotency matching across KSeF and GoPOS imports.
    /// </summary>
    public static string NormalizeKey(string? rawName) =>
        NormalizeDisplay(rawName).ToUpperInvariant();
}
