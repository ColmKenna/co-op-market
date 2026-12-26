using CoopMarket.Web.Services;

namespace CoopMarket.Api.UnitTests;

public sealed class RoleNavigationTests
{
    [Theory]
    [InlineData(CommerceRole.Wholesaler, new[] { "Products", "Orders", "Customers", "Affiliations" })]
    [InlineData(CommerceRole.Retailer, new[] { "Browse", "My orders", "Meetings", "My catalogue" })]
    [InlineData(CommerceRole.Customer, new[] { "Browse", "Buying groups", "My orders", "Local sharing" })]
    [InlineData(CommerceRole.Salesperson, new[] { "Wholesalers", "Meetings", "Pipeline", "Locations" })]
    public void Should_DefineExactFourEntriesPerRole_WithoutCartProfileOrSettings(CommerceRole role, string[] expected)
    {
        IReadOnlyList<RoleNavItem> entries = RoleNavigation.EntriesFor(role);

        Assert.Equal(expected, entries.Select(item => item.Label));
        Assert.DoesNotContain(entries, item => item.Label.Contains("Cart", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, item => item.Label.Contains("Profile", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, item => item.Label.Contains("Settings", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Should_ShowOnlyEntriesWhosePagesExist()
    {
        Assert.Empty(RoleNavigation.VisibleEntriesFor(null));
        Assert.Empty(RoleNavigation.VisibleEntriesFor(CommerceRole.Wholesaler));
        Assert.Empty(RoleNavigation.VisibleEntriesFor(CommerceRole.Retailer));
        Assert.Empty(RoleNavigation.VisibleEntriesFor(CommerceRole.Salesperson));
        RoleNavItem customerItem = Assert.Single(RoleNavigation.VisibleEntriesFor(CommerceRole.Customer));
        Assert.Equal(("Local sharing", "/Listings/Index"), (customerItem.Label, customerItem.Page));
    }

    [Fact]
    public void Should_ProvideDistinctSearchPlaceholdersPerRole()
    {
        string[] placeholders =
        [
            RoleNavigation.SearchPlaceholderFor(null),
            RoleNavigation.SearchPlaceholderFor(CommerceRole.Wholesaler),
            RoleNavigation.SearchPlaceholderFor(CommerceRole.Retailer),
            RoleNavigation.SearchPlaceholderFor(CommerceRole.Customer),
            RoleNavigation.SearchPlaceholderFor(CommerceRole.Salesperson)
        ];

        Assert.Equal(placeholders.Length, placeholders.Distinct(StringComparer.Ordinal).Count());
        Assert.All(placeholders, text => Assert.False(string.IsNullOrWhiteSpace(text)));
    }

    [Theory]
    [InlineData("/Listings/Index", "/Listings/Index", true)]
    [InlineData("/Listings/Details", "/Listings/Index", true)]
    [InlineData("/Activity", "/Listings/Index", false)]
    [InlineData(null, "/Listings/Index", false)]
    public void Should_HighlightActiveRailEntry(string? currentPage, string itemPage, bool expected) =>
        Assert.Equal(expected, RoleNavigation.IsActivePage(currentPage, itemPage));
}
