namespace Profitics.Domain.Common;

/// <summary>
/// Resolves current Polish local date consistently across Windows and Linux containers.
/// </summary>
public static class PolishTimeHelper
{
    private static readonly TimeZoneInfo WarsawTimeZone = ResolveWarsawTimeZone();

    public static DateOnly GetToday(TimeProvider timeProvider)
    {
        var utcNow = timeProvider.GetUtcNow();
        var warsawTime = TimeZoneInfo.ConvertTime(utcNow, WarsawTimeZone);
        return DateOnly.FromDateTime(warsawTime.DateTime);
    }

    public static DateTime GetLocalDateStartUtc(DateOnly localDate)
    {
        var unspecified = localDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, WarsawTimeZone);
    }

    public static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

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
