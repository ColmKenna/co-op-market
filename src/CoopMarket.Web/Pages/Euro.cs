using System.Globalization;

namespace CoopMarket.Web.Pages;

/// <summary>Writes the euro cents that members pay each other.</summary>
internal static class Euro
{
    /// <summary>Such as "€1,250.00".</summary>
    public static string Describe(long cents) => "€" + (cents / 100m).ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>Such as "1250.00", as a member types it.</summary>
    public static string ToInput(int cents) => (cents / 100m).ToString("F2", CultureInfo.InvariantCulture);
}
