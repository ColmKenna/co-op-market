using System.Globalization;

namespace CoopMarket.Api.Validation;

internal static class EuroAmount
{
    /// <summary>Reads an amount from €0.50 to €999,999.99 that was typed with a decimal point.</summary>
    /// <returns>The amount in cents, or null when it is anything else.</returns>
    internal static int? ParseCents(string input)
    {
        string value = input.Trim();
        if (value.Length > 9 || !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount)
            || amount is < 0.50m or > 999999.99m || amount.Scale > 2)
            return null;
        return (int)(amount * 100);
    }
}
