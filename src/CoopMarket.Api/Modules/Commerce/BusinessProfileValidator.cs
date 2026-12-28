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

        string name = ValidateName(input.Name, errors);
        string contactEmail = ValidateContactEmail(input.ContactEmail, errors);
        string? vatNumber = ValidateVatNumber(input.IsNotVatRegistered, input.VatNumber, errors);
        (string addressLine1, string? addressLine2) = ValidateAddress(input.AddressLine1, input.AddressLine2, errors);
        string place = ValidatePlace(input.Place, places, errors);
        string? postcode = ValidatePostcode(input.Postcode, errors);
        string? phone = ValidatePhone(input.Phone, errors);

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

    private static string ValidateName(string? rawName, Dictionary<string, string[]> errors)
    {
        string name = rawName?.Trim() ?? "";
        if (name.Length > Business.NameMaxLength)
            errors["name"] = [$"Enter a business name of up to {Business.NameMaxLength} characters."];
        return name;
    }

    private static string ValidateContactEmail(string? rawEmail, Dictionary<string, string[]> errors)
    {
        string contactEmail = rawEmail?.Trim() ?? "";
        if (contactEmail.Length > Business.ContactEmailMaxLength)
            errors["contactEmail"] = [$"Enter an email address of up to {Business.ContactEmailMaxLength} characters."];
        else if (contactEmail.Length > 0 && !IsValidEmail(contactEmail))
            errors["contactEmail"] = ["Enter a valid email address."];
        return contactEmail;
    }

    private static string? ValidateVatNumber(
        bool isNotVatRegistered, string? rawVatNumber, Dictionary<string, string[]> errors)
    {
        if (isNotVatRegistered)
        {
            if (!string.IsNullOrWhiteSpace(rawVatNumber))
                errors["vatNumber"] = ["Clear the VAT number if you aren't registered for VAT."];
            return null;
        }

        if (string.IsNullOrWhiteSpace(rawVatNumber))
            return null;

        if (VatNumberValidator.TryNormalize(rawVatNumber, out string validVat))
            return validVat;

        errors["vatNumber"] =
        [
            "Enter a valid Irish (IE) or Northern Ireland/UK (XI or GB) VAT number, or tick that you aren't registered for VAT."
        ];
        return null;
    }

    private static (string AddressLine1, string? AddressLine2) ValidateAddress(
        string? rawLine1, string? rawLine2, Dictionary<string, string[]> errors)
    {
        string addressLine1 = rawLine1?.Trim() ?? "";
        if (addressLine1.Length > Business.AddressLineMaxLength)
            errors["addressLine1"] = [$"Enter an address line of up to {Business.AddressLineMaxLength} characters."];

        string? addressLine2 = NullIfBlank(rawLine2);
        if (addressLine2 is not null && addressLine2.Length > Business.AddressLineMaxLength)
            errors["addressLine2"] = [$"Enter an address line of up to {Business.AddressLineMaxLength} characters."];

        return (addressLine1, addressLine2);
    }

    private static string ValidatePlace(string? rawPlaceInput, PlaceDirectory places, Dictionary<string, string[]> errors)
    {
        string rawPlace = rawPlaceInput?.Trim() ?? "";
        if (rawPlace.Length == 0)
            return "";

        if (places.Find(rawPlace) is { } area)
            return area.Name;

        errors["place"] = [PlacesEndpoints.Unknown];
        return "";
    }

    private static string? ValidatePostcode(string? rawPostcode, Dictionary<string, string[]> errors)
    {
        string? postcode = NullIfBlank(rawPostcode)?.ToUpperInvariant();
        if (postcode is not null && postcode.Length > Business.PostcodeMaxLength)
            errors["postcode"] = [$"Enter a postcode of up to {Business.PostcodeMaxLength} characters."];
        return postcode;
    }

    private static string? ValidatePhone(string? rawPhone, Dictionary<string, string[]> errors)
    {
        string? phone = NullIfBlank(rawPhone);
        if (phone is not null && !PhoneNumber.IsValid(phone))
            errors["phone"] = [PhoneNumber.Error];
        return phone;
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
