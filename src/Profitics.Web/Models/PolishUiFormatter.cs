using System.Globalization;
using Profitics.Domain.Enums;

namespace Profitics.Web.Models;

/// <summary>
/// Central Polish formatting and enum-to-label helpers for Razor MVC views.
/// </summary>
public static class PolishUiFormatter
{
    public static readonly CultureInfo PolishCulture = CultureInfo.GetCultureInfo("pl-PL");

    private static readonly TimeZoneInfo WarsawTimeZone = ResolveWarsawTimeZone();

    public static string FormatPln(decimal amount) =>
        $"{amount.ToString("N2", PolishCulture)} zł";

    public static string FormatDecimal(decimal value, int decimals = 2) =>
        value.ToString($"N{decimals}", PolishCulture);

    public static string FormatPercent(decimal? percent) =>
        percent.HasValue ? $"{percent.Value.ToString("N2", PolishCulture)}%" : "Brak danych sprzedażowych";

    public static string FormatDate(DateOnly date) =>
        date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    public static string FormatIsoDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string FormatWarsawDateTime(DateTime utcDateTime)
    {
        var utc = DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, WarsawTimeZone);
        return local.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    public static (string Label, string BadgeCss) GetPaymentStatusBadge(PaymentStatus status) => status switch
    {
        PaymentStatus.Paid => ("Opłacona", "text-bg-success"),
        PaymentStatus.PartiallyPaid => ("Częściowo opłacona", "text-bg-info"),
        PaymentStatus.Unpaid => ("Nieopłacona", "text-bg-warning"),
        PaymentStatus.Overdue => ("Przeterminowana", "text-bg-danger"),
        _ => (status.ToString(), "text-bg-secondary")
    };

    public static (string Label, string BadgeCss) GetCostBenchmarkBadge(decimal? percent)
    {
        if (!percent.HasValue)
        {
            return ("Brak danych", "text-bg-secondary");
        }

        if (percent.Value <= 30.00m)
        {
            return ("Optymalny (<=30%)", "text-bg-success");
        }

        if (percent.Value <= 35.00m)
        {
            return ("Ostrzeżenie (30–35%)", "text-bg-warning");
        }

        return ("Krytyczny (>35%)", "text-bg-danger");
    }

    public static string GetCategorizationSourceLabel(CategorizationSource source) => source switch
    {
        CategorizationSource.SupplierNipRule => "Reguła NIP dostawcy",
        CategorizationSource.KeywordRule => "Słowa kluczowe",
        CategorizationSource.FallbackUnassigned => "Domyślna (do przypisania)",
        CategorizationSource.ManualOverride => "Ręczne przypisanie",
        _ => source.ToString()
    };

    public static string GetIngestionSourceLabel(IngestionSource source) => source switch
    {
        IngestionSource.ManualUpload => "Import ręczny XML",
        IngestionSource.KsefApi => "KSeF API 2.0",
        IngestionSource.DemoSeeder => "Dane demo",
        _ => source.ToString()
    };

    public static string GetRuleTypeLabel(RuleType ruleType) => ruleType switch
    {
        RuleType.SupplierNip => "NIP dostawcy",
        RuleType.ProductKeyword => "Słowo kluczowe produktu",
        _ => ruleType.ToString()
    };

    public static string GetSalesMatchTypeLabel(SalesRuleMatchType matchType) => matchType switch
    {
        SalesRuleMatchType.ExactNormalizedName => "Dokładna nazwa produktu",
        SalesRuleMatchType.KeywordContains => "Zawiera słowo kluczowe",
        _ => matchType.ToString()
    };

    public static (string Label, string BadgeCss) GetSalesCategoryBadge(SalesCategory category) => category switch
    {
        SalesCategory.Kitchen => ("Kuchnia", "text-bg-success"),
        SalesCategory.Bar => ("Bar", "text-bg-primary"),
        SalesCategory.Packaging => ("Opakowania", "text-bg-secondary"),
        SalesCategory.Excluded => ("Wykluczone (Napiwki)", "text-bg-dark"),
        SalesCategory.Unmapped => ("Nieprzypisane", "text-bg-warning"),
        _ => (category.ToString(), "text-bg-secondary")
    };

    public static (string Label, string BadgeCss) GetSyncStatusBadge(SyncStatus status) => status switch
    {
        SyncStatus.Succeeded => ("Zakończona sukcesem", "text-bg-success"),
        SyncStatus.PartiallyFailed => ("Częściowe błędy", "text-bg-warning"),
        SyncStatus.Failed => ("Błąd synchronizacji", "text-bg-danger"),
        _ => (status.ToString(), "text-bg-secondary")
    };

    public static bool TryParseDecimalFlexible(string? raw, out decimal parsed)
    {
        parsed = 0m;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed))
        {
            return true;
        }

        return decimal.TryParse(cleaned, NumberStyles.Number, PolishCulture, out parsed);
    }

    private static TimeZoneInfo ResolveWarsawTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
        }
    }
}
