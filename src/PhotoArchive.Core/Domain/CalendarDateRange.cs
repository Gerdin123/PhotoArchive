namespace PhotoArchive.Core.Domain;

/// <summary>Inclusive calendar days in a supplied timezone; no midnight/24-hour assumptions are needed.</summary>
public sealed record CalendarDateRange(DateOnly? From = null, DateOnly? Through = null)
{
    public bool IsActive => From is not null || Through is not null;
    public bool Contains(DateTimeOffset? instant, TimeZoneInfo timeZone)
    {
        if (!IsActive) return true;
        if (instant is null) return false;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant.Value, timeZone).DateTime);
        return (From is null || day >= From) && (Through is null || day <= Through);
    }

    public CalendarDateRange Intersect(CalendarDateRange other) => new(
        From is null ? other.From : other.From is null ? From : From > other.From ? From : other.From,
        Through is null ? other.Through : other.Through is null ? Through : Through < other.Through ? Through : other.Through);

    public static CalendarDateRange ForPeriod(int? year, int? decade)
    {
        // Keep the existing Home rule: a valid year takes precedence over a decade.
        if (year is >= 1 and <= 9999) return new(new(year.Value, 1, 1), new(year.Value, 12, 31));
        if (decade is >= 1 and <= 9999)
        {
            var start = decade.Value / 10 * 10;
            return new(new(Math.Max(1, start), 1, 1), new(Math.Min(9999, start + 9), 12, 31));
        }
        return new();
    }
}
