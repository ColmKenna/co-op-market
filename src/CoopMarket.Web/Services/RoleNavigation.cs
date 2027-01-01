namespace CoopMarket.Web.Services;

/// <summary>An entry in the role-specific left navigation rail. Rendered only once <see cref="Page" /> exists.</summary>
public sealed record RoleNavItem(string Label, string? Page);

/// <summary>Authoritative left-rail entries, search placeholders and role badge styling for US-061.</summary>
public static class RoleNavigation
{
    private static readonly RoleNavItem[] WholesalerEntries =
    [
        new("Products", "/Products/Index"),
        new("Orders", "/Orders/Received"),
        new("Customers", "/Credit/Index"),
        new("Affiliations", "/Commerce/Affiliations")
    ];

    private static readonly RoleNavItem[] RetailerEntries =
    [
        new("Browse", "/Catalogue/Index"),
        new("My orders", "/Orders/Index"),
        new("Meetings", "/Meetings/Index"),
        new("My catalogue", "/Products/Index")
    ];

    private static readonly RoleNavItem[] CustomerEntries =
    [
        new("Browse", "/Catalogue/Index"),
        new("Buying groups", "/BuyingGroups/Index"),
        new("My orders", "/Orders/Index"),
        new("Local sharing", "/Listings/Index")
    ];

    private static readonly RoleNavItem[] SalespersonEntries =
    [
        new("Wholesalers", "/Commerce/Wholesalers"),
        new("Meetings", "/Meetings/Index"),
        new("Pipeline", "/Pipeline/Index"),
        new("Locations", "/Locations/Index")
    ];

    public static IReadOnlyList<RoleNavItem> EntriesFor(CommerceRole role) => role switch
    {
        CommerceRole.Wholesaler => WholesalerEntries,
        CommerceRole.Retailer => RetailerEntries,
        CommerceRole.Customer => CustomerEntries,
        CommerceRole.Salesperson => SalespersonEntries,
        _ => []
    };

    public static IReadOnlyList<RoleNavItem> VisibleEntriesFor(CommerceRole? role) =>
        role is { } active
            ? [.. EntriesFor(active).Where(item => item.Page is not null)]
            : [];

    public static string SearchPlaceholderFor(CommerceRole? role) => role switch
    {
        CommerceRole.Wholesaler => "Search products, orders and customers",
        CommerceRole.Retailer => "Search wholesale products and suppliers",
        CommerceRole.Customer => "Search products, buying groups and local sharing",
        CommerceRole.Salesperson => "Search wholesalers, retailers and locations",
        _ => "Search local sharing by town or village"
    };

    public static string RoleLabel(CommerceRole? role) => role switch
    {
        CommerceRole.Wholesaler => "Wholesaler",
        CommerceRole.Retailer => "Retailer",
        CommerceRole.Salesperson => "Salesperson",
        CommerceRole.Customer => "Customer",
        _ => "Member"
    };

    public static string RoleBadgeCssClass(CommerceRole? role) => role switch
    {
        CommerceRole.Wholesaler => "role-pill--wholesaler",
        CommerceRole.Retailer => "role-pill--retailer",
        CommerceRole.Salesperson => "role-pill--salesperson",
        CommerceRole.Customer => "role-pill--customer",
        _ => "role-pill--member"
    };

    public static bool IsActivePage(string? currentPage, string itemPage)
    {
        if (string.IsNullOrEmpty(currentPage))
            return false;

        if (string.Equals(currentPage, itemPage, StringComparison.OrdinalIgnoreCase))
            return true;

        return (string.Equals(itemPage, "/Listings/Index", StringComparison.OrdinalIgnoreCase) &&
                currentPage.StartsWith("/Listings/", StringComparison.OrdinalIgnoreCase)) ||
               (string.Equals(itemPage, "/Meetings/Index", StringComparison.OrdinalIgnoreCase) &&
                currentPage.StartsWith("/Meetings/", StringComparison.OrdinalIgnoreCase)) ||
               (string.Equals(itemPage, "/Pipeline/Index", StringComparison.OrdinalIgnoreCase) &&
                currentPage.StartsWith("/Pipeline/", StringComparison.OrdinalIgnoreCase)) ||
               (string.Equals(itemPage, "/Locations/Index", StringComparison.OrdinalIgnoreCase) &&
                currentPage.StartsWith("/Locations/", StringComparison.OrdinalIgnoreCase));
    }
}
