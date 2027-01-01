using System.Globalization;

namespace CoopMarket.Web.Pages;

internal static class IrishTime
{
    private static readonly TimeZoneInfo Ireland = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");

    /// <summary>Today's date in Ireland, where every member is.</summary>
    public static DateOnly Today(TimeProvider clock) => ToIrishDate(clock.GetUtcNow());

    /// <summary>The date in Ireland corresponding to a UTC or offset timestamp.</summary>
    public static DateOnly ToIrishDate(DateTimeOffset time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, Ireland).DateTime);

    /// <summary>HTML date input format (yyyy-MM-dd).</summary>
    public static string ToHtmlDate(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Inclusive date bounds from Irish today through one year later.</summary>
    public static (DateOnly Min, DateOnly Max) WithinOneYearRange(DateOnly today) => (today, today.AddYears(1));

    /// <summary>Inclusive date bounds from Irish today through one year later.</summary>
    public static (DateOnly Min, DateOnly Max) WithinOneYearRange(TimeProvider clock) => WithinOneYearRange(Today(clock));

    /// <summary>Inclusive date bounds for extending a loan: after the current due date (or today when overdue) through one year from today.</summary>
    public static (DateOnly Min, DateOnly Max) LaterDueDateRange(DateOnly today, DateOnly? currentDueOn) =>
        (currentDueOn is { } due && due >= today ? due.AddDays(1) : today, today.AddYears(1));

    /// <summary>Inclusive date bounds for extending a loan using the Irish calendar clock.</summary>
    public static (DateOnly Min, DateOnly Max) LaterDueDateRange(TimeProvider clock, DateOnly? currentDueOn) =>
        LaterDueDateRange(Today(clock), currentDueOn);

    /// <summary>Such as "24 December 2026".</summary>
    public static string Describe(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The day in Ireland, such as "24 December 2026".</summary>
    public static string DescribeDay(DateTimeOffset time) => Describe(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, Ireland).DateTime));

    /// <summary>Such as "December 2026".</summary>
    public static string DescribeMonth(DateOnly day) => day.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The month in Ireland, such as "December 2026".</summary>
    public static string DescribeMonth(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, Ireland).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>Such as "24 December at 17:45", as the clocks in Ireland show it.</summary>
    public static string Describe(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, Ireland).ToString("d MMMM 'at' HH:mm", CultureInfo.InvariantCulture);
}
