using System.Globalization;

namespace CoopMarket.Api.Validation;

internal static class DateRangeParser
{
    internal const string WithinOneYearError = "Choose a date from today to a year from now.";

    /// <summary>Parses a yyyy-MM-dd date within <paramref name="today" /> through one year later, inclusive.</summary>
    internal static bool TryParseWithinOneYear(string? value, DateOnly today, out DateOnly date)
    {
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed) &&
            parsed >= today &&
            parsed <= today.AddYears(1))
        {
            date = parsed;
            return true;
        }

        date = default;
        return false;
    }
}
