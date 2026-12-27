using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Checks the form of a phone number, not whether it exists. It is kept as it was typed.</summary>
internal static class PhoneNumber
{
    public const string Error = "Enter a phone number, for example 021 123 4567 or +353 21 123 4567.";

    public static bool IsValid(string phone) =>
        phone.Length <= Business.PhoneMaxLength &&
        phone.Count(char.IsAsciiDigit) is >= 7 and <= 15 &&
        phone.LastIndexOf('+') <= 0 &&
        phone.All(character => char.IsAsciiDigit(character) || character is ' ' or '+' or '-' or '(' or ')');
}
