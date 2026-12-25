namespace CoopMarket.Api.Places;

internal static class Ireland
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");

    /// <summary>Today's date in Ireland, where every member is.</summary>
    public static DateOnly Today(TimeProvider clock) =>
        DateOnly.FromDateTime(At(clock.GetUtcNow()).DateTime);

    /// <summary>The same moment, as the clocks in Ireland show it.</summary>
    public static DateTimeOffset At(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Zone);
}
