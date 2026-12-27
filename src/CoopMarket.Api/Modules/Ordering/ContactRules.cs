using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>Checks who an order is for and where it goes.</summary>
internal static class ContactRules
{
    /// <summary>The same without spaces around the values, and null for what was left blank.</summary>
    public static ContactInput Clean(ContactInput input) => new(
        Clean(input.Name), Clean(input.Phone), Clean(input.Line1), Clean(input.Line2), Clean(input.Town), Clean(input.County),
        Clean(input.Postcode)?.ToUpperInvariant());

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <param name="contact">Cleaned already.</param>
    /// <param name="needsAddress">Whether anything is delivered.</param>
    public static Dictionary<string, string[]> Check(ContactInput contact, bool needsAddress)
    {
        Dictionary<string, string[]> errors = [];
        Require("name", contact.Name, "Enter your name.", DeliveryAddress.NameLimit);
        if (contact.Phone is null || !PhoneNumber.IsValid(contact.Phone))
            errors["phone"] = [PhoneNumber.Error];
        Limit("line1", contact.Line1, DeliveryAddress.LineLimit);
        Limit("line2", contact.Line2, DeliveryAddress.LineLimit);
        Limit("town", contact.Town, DeliveryAddress.LineLimit);
        Limit("postcode", contact.Postcode, Business.PostcodeMaxLength);
        if (needsAddress)
        {
            Require("line1", contact.Line1, "Enter the first line of the address.", DeliveryAddress.LineLimit);
            Require("town", contact.Town, "Enter the town or village.", DeliveryAddress.LineLimit);
        }

        if (contact.County is null ? needsAddress : !DeliveryEndpoints.Counties.Contains(contact.County))
            errors["county"] = ["Choose the county."];
        return errors;

        void Require(string key, string? value, string message, int limit)
        {
            if (value is null)
                errors[key] = [message];
            else
                Limit(key, value, limit);
        }

        void Limit(string key, string? value, int limit)
        {
            if (value?.Length > limit)
                errors[key] = [$"Use up to {limit} characters."];
        }
    }
}
