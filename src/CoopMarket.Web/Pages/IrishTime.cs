using System.Globalization;

namespace CoopMarket.Web.Pages;

internal static class IrishTime
{
    private static readonly TimeZoneInfo Ireland = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");

    /// <summary>Today's date in Ireland, where every member is.</summary>
    public static DateOnly Today(TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Ireland).DateTime);

    /// <summary>Such as "24 December 2026".</summary>
    public static string Describe(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The day in Ireland, such as "24 December 2026".</summary>
    public static string DescribeDay(DateTimeOffset time) => Describe(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, Ireland).DateTime));

    /// <summary>The month in Ireland, such as "December 2026".</summary>
    public static string DescribeMonth(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, Ireland).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>Such as "24 December at 17:45", as the clocks in Ireland show it.</summary>
    public static string Describe(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, Ireland).ToString("d MMMM 'at' HH:mm", CultureInfo.InvariantCulture);
}
