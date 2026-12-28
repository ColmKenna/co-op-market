using System.Net.Mail;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Commerce;

internal static class BusinessProfileValidator
{
    public static Dictionary<string, string[]> Validate(
        BusinessProfileInput input, PlaceDirectory places, out NormalizedBusiness normalized)
    {
        var errors = new Dictionary<string, string[]>();

        string name = input.Name?.Trim() ?? "";
        if (name.Length > Business.NameMaxLength)
            errors["name"] = [$"Enter a business name of up to {Business.NameMaxLength} characters."];

        string contactEmail = input.ContactEmail?.Trim() ?? "";
        if (contactEmail.Length > Business.ContactEmailMaxLength)
            errors["contactEmail"] = [$"Enter an email address of up to {Business.ContactEmailMaxLength} characters."];
        else if (contactEmail.Length > 0 && !IsValidEmail(contactEmail))
            errors["contactEmail"] = ["Enter a valid email address."];

        string? vatNumber = null;
        if (input.IsNotVatRegistered)
        {
            if (!string.IsNullOrWhiteSpace(input.VatNumber))
                errors["vatNumber"] = ["Clear the VAT number if you aren't registered for VAT."];
        }
        else if (!string.IsNullOrWhiteSpace(input.VatNumber))
        {
            if (!VatNumberValidator.TryNormalize(input.VatNumber, out string validVat))
                errors["vatNumber"] =
                [
                    "Enter a valid Irish (IE) or Northern Ireland/UK (XI or GB) VAT number, or tick that you aren't registered for VAT."
                ];
            else
                vatNumber = validVat;
        }

        string addressLine1 = input.AddressLine1?.Trim() ?? "";
        if (addressLine1.Length > Business.AddressLineMaxLength)
            errors["addressLine1"] = [$"Enter an address line of up to {Business.AddressLineMaxLength} characters."];

        string? addressLine2 = NullIfBlank(input.AddressLine2);
        if (addressLine2 is not null && addressLine2.Length > Business.AddressLineMaxLength)
            errors["addressLine2"] = [$"Enter an address line of up to {Business.AddressLineMaxLength} characters."];

        string place = "";
        string rawPlace = input.Place?.Trim() ?? "";
        if (rawPlace.Length > 0)
        {
            if (places.Find(rawPlace) is { } area)
                place = area.Name;
            else
                errors["place"] = [PlacesEndpoints.Unknown];
        }

        string? postcode = NullIfBlank(input.Postcode)?.ToUpperInvariant();
        if (postcode is not null && postcode.Length > Business.PostcodeMaxLength)
            errors["postcode"] = [$"Enter a postcode of up to {Business.PostcodeMaxLength} characters."];

        string? phone = NullIfBlank(input.Phone);
        if (phone is not null && !PhoneNumber.IsValid(phone))
            errors["phone"] = [PhoneNumber.Error];

        normalized = new NormalizedBusiness(
            name, contactEmail, input.IsNotVatRegistered, vatNumber, addressLine1, addressLine2, place, postcode,
            phone);
        return errors;
    }

    public static List<string> DescribeChanges(Business existing, NormalizedBusiness next)
    {
        List<string> changed = [];
        if (!string.Equals(existing.Name, next.Name, StringComparison.Ordinal))
            changed.Add("Name");
        if (!string.Equals(existing.ContactEmail, next.ContactEmail, StringComparison.Ordinal))
            changed.Add("Contact email");
        if (existing.IsNotVatRegistered != next.IsNotVatRegistered)
            changed.Add("VAT registration");
        if (!string.Equals(existing.VatNumber, next.VatNumber, StringComparison.Ordinal))
            changed.Add("VAT number");
        if (!string.Equals(existing.AddressLine1, next.AddressLine1, StringComparison.Ordinal))
            changed.Add("Address line 1");
        if (!string.Equals(existing.AddressLine2, next.AddressLine2, StringComparison.Ordinal))
            changed.Add("Address line 2");
        if (!string.Equals(existing.Place, next.Place, StringComparison.Ordinal))
            changed.Add("Town or village");
        if (!string.Equals(existing.Postcode, next.Postcode, StringComparison.Ordinal))
            changed.Add("Postcode");
        if (!string.Equals(existing.Phone, next.Phone, StringComparison.Ordinal))
            changed.Add("Phone number");
        return changed;
    }

    private static bool IsValidEmail(string email) =>
        !email.Any(char.IsWhiteSpace) &&
        MailAddress.TryCreate(email, out MailAddress? parsed) &&
        string.Equals(parsed.Address, email, StringComparison.Ordinal) &&
        parsed.Host.Contains('.');

    private static string? NullIfBlank(string? value)
    {
        string trimmed = value?.Trim() ?? "";
        return trimmed.Length == 0 ? null : trimmed;
    }
}

internal sealed record NormalizedBusiness(
    string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode, string? Phone);
