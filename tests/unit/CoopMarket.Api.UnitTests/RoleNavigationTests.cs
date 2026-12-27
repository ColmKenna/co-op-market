using CoopMarket.Web.Pages;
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
        var wholesale = RoleNavigation.VisibleEntriesFor(CommerceRole.Wholesaler);
        Assert.Equal(3, wholesale.Count);
        Assert.Equal(("Products", "/Products/Index"), (wholesale[0].Label, wholesale[0].Page));
        Assert.Equal(("Customers", "/Credit/Index"), (wholesale[1].Label, wholesale[1].Page));
        RoleNavItem wholesalerItem = wholesale[2];
        Assert.Equal(("Affiliations", "/Commerce/Affiliations"), (wholesalerItem.Label, wholesalerItem.Page));
        var retailEntries = RoleNavigation.VisibleEntriesFor(CommerceRole.Retailer);
        Assert.Equal(2, retailEntries.Count);
        Assert.Equal(("Browse", "/Catalogue/Index"), (retailEntries[0].Label, retailEntries[0].Page));
        RoleNavItem retail = retailEntries[1];
        Assert.Equal(("My catalogue", "/Products/Index"), (retail.Label, retail.Page));
        RoleNavItem salespersonItem = Assert.Single(RoleNavigation.VisibleEntriesFor(CommerceRole.Salesperson));
        Assert.Equal(("Wholesalers", "/Commerce/Wholesalers"), (salespersonItem.Label, salespersonItem.Page));
        var customerItemEntries = RoleNavigation.VisibleEntriesFor(CommerceRole.Customer);
        Assert.Equal(2, customerItemEntries.Count);
        Assert.Equal(("Browse", "/Catalogue/Index"), (customerItemEntries[0].Label, customerItemEntries[0].Page));
        RoleNavItem customerItem = customerItemEntries[1];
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
    [InlineData("/Commerce/Affiliations", "/Commerce/Affiliations", true)]
    [InlineData("/Commerce/Wholesalers", "/Commerce/Wholesalers", true)]
    [InlineData("/Commerce/Affiliations", "/Commerce/Wholesalers", false)]
    [InlineData("/Activity", "/Listings/Index", false)]
    [InlineData(null, "/Listings/Index", false)]
    public void Should_HighlightActiveRailEntry(string? currentPage, string itemPage, bool expected) =>
        Assert.Equal(expected, RoleNavigation.IsActivePage(currentPage, itemPage));

    [Theory]
    [InlineData(AlertKind.AffiliationRequested, "/Commerce/Affiliations", "Sam asked to represent Emerald Growers")]
    [InlineData(AlertKind.AffiliationAccepted, "/Commerce/Wholesalers", "Emerald Growers accepted your affiliation request")]
    [InlineData(AlertKind.AffiliationDeclined, "/Commerce/Wholesalers", "Emerald Growers declined your affiliation request")]
    [InlineData(AlertKind.AffiliationEndedByWholesaler, "/Commerce/Wholesalers", "Emerald Growers ended your affiliation")]
    [InlineData(AlertKind.AffiliationEndedBySalesperson, "/Commerce/Affiliations", "Sam ended their affiliation with Emerald Growers")]
    public void Should_DescribeAndRouteAffiliationAlerts(AlertKind kind, string expectedPage, string expectedText)
    {
        var alert = new AlertDto(
            Guid.NewGuid(), kind, Guid.NewGuid(), "Emerald Growers", "Sam",
            new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero), IsSeen: false);

        Assert.Equal(expectedPage, ActivityModel.PageFor(alert));
        Assert.Equal(expectedText, ActivityModel.Describe(alert));
    }
}
