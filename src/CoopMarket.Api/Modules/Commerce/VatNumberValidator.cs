using System.Text.RegularExpressions;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Checks the form of Irish (IE) and Northern Ireland/UK (XI and GB) VAT numbers, not whether they exist.</summary>
internal static partial class VatNumberValidator
{
    public static bool TryNormalize(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = "";
            return false;
        }

        string candidate = Separators().Replace(raw, "").ToUpperInvariant();
        if (IrishVat().IsMatch(candidate) || UkVat().IsMatch(candidate))
        {
            normalized = candidate;
            return true;
        }

        normalized = "";
        return false;
    }

    [GeneratedRegex(@"[\s-]+")]
    private static partial Regex Separators();

    // Revenue formats: 7 digits + 1 letter (+ optional W or A-I), or older 1 digit + letter/+/ * + 5 digits + letter.
    [GeneratedRegex(@"^IE(?:[0-9]{7}[A-W][A-IW]?|[0-9][A-Z+*][0-9]{5}[A-W])$")]
    private static partial Regex IrishVat();

    // Northern Ireland (XI) and UK (GB): 9 digits, 12 digits (branch), GD000-499 or HA500-999.
    [GeneratedRegex(@"^(?:XI|GB)(?:[0-9]{9}(?:[0-9]{3})?|GD[0-4][0-9]{2}|HA[5-9][0-9]{2})$")]
    private static partial Regex UkVat();
}
