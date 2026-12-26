using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>The marketplace roles a member can choose. Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommerceRole>))]
internal enum CommerceRole
{
    Wholesaler = 1,
    Retailer = 2,
    Salesperson = 3,
    Customer = 4
}

internal static class CommerceRoles
{
    public static bool NeedsBusinessProfile(CommerceRole role) => role is CommerceRole.Wholesaler or CommerceRole.Retailer;

    public static bool NeedsBusinessProfile(IEnumerable<CommerceRole> roles) => roles.Any(NeedsBusinessProfile);
}
