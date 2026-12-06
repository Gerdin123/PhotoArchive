using PhotoArchive.Core.Domain;

namespace PhotoArchive.Core.Tests;

public sealed class CalendarDateRangeTests
{
    [Theory]
    [InlineData("2020-03-28T22:59:59Z", "2020-03-29", false)]
    [InlineData("2020-03-28T23:00:00Z", "2020-03-29", true)]
    [InlineData("2020-03-29T21:59:59.9999999Z", "2020-03-29", true)]
    [InlineData("2020-03-29T22:00:00Z", "2020-03-29", false)]
    [InlineData("2020-10-24T21:59:59Z", "2020-10-25", false)]
    [InlineData("2020-10-24T22:00:00Z", "2020-10-25", true)]
    [InlineData("2020-10-25T22:59:59.9999999Z", "2020-10-25", true)]
    [InlineData("2020-10-25T23:00:00Z", "2020-10-25", false)]
    public void Inclusive_days_cover_short_and_long_DST_days(string instant, string calendarDay, bool expected)
    {
        var day = DateOnly.ParseExact(calendarDay, "yyyy-MM-dd");
        Assert.Equal(expected, new CalendarDateRange(day, day).Contains(DateTimeOffset.Parse(instant), CentralEuropeanTime()));
    }

    [Fact]
    public void Recorded_offset_is_converted_before_comparing_calendar_days()
    {
        var range = new CalendarDateRange(new(2020, 1, 2), new(2020, 1, 2));
        Assert.True(range.Contains(new(2020, 1, 1, 23, 30, 0, TimeSpan.Zero), CentralEuropeanTime()));
        Assert.False(range.Contains(new(2020, 1, 2, 0, 30, 0, TimeSpan.FromHours(5)), CentralEuropeanTime()));
    }

    [Fact]
    public void Open_bounds_missing_dates_and_disjoint_intersections_are_defined()
    {
        Assert.True(new CalendarDateRange().Contains(null, TimeZoneInfo.Utc));
        Assert.False(new CalendarDateRange(new(2020, 1, 1)).Contains(null, TimeZoneInfo.Utc));
        Assert.True(new CalendarDateRange(Through: new(2020, 1, 2)).Contains(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc));
        var intersection = new CalendarDateRange(new(2019, 12, 31), new(2020, 1, 2)).Intersect(CalendarDateRange.ForPeriod(2020, null));
        Assert.Equal(new DateOnly(2020, 1, 1), intersection.From);
        Assert.Equal(new DateOnly(2020, 1, 2), intersection.Through);
        Assert.False(intersection.Intersect(CalendarDateRange.ForPeriod(2021, null)).Contains(new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData(1, null, "0001-01-01", "0001-12-31")]
    [InlineData(9999, null, "9999-01-01", "9999-12-31")]
    [InlineData(null, 1, "0001-01-01", "0009-12-31")]
    [InlineData(null, 2025, "2020-01-01", "2029-12-31")]
    [InlineData(null, 9999, "9990-01-01", "9999-12-31")]
    [InlineData(2020, 1990, "2020-01-01", "2020-12-31")]
    public void Calendar_periods_handle_boundaries_and_keep_existing_year_precedence(int? year, int? decade, string from, string through)
    {
        var period = CalendarDateRange.ForPeriod(year, decade);
        Assert.Equal(DateOnly.ParseExact(from, "yyyy-MM-dd"), period.From);
        Assert.Equal(DateOnly.ParseExact(through, "yyyy-MM-dd"), period.Through);
    }

    public static TimeZoneInfo CentralEuropeanTime()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday);
        return TimeZoneInfo.CreateCustomTimeZone("Fixture Central European", TimeSpan.FromHours(1), "Fixture CET", "Fixture CET", "Fixture CEST",
            [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1), start, end)]);
    }
}
