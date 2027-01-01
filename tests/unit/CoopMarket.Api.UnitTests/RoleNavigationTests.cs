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
        Assert.Equal(
            [("Products", "/Products/Index"), ("Orders", "/Orders/Received"), ("Customers", "/Credit/Index"), ("Affiliations", "/Commerce/Affiliations")],
            Visible(CommerceRole.Wholesaler));
        Assert.Equal(
            [("Browse", "/Catalogue/Index"), ("My orders", "/Orders/Index"), ("Meetings", "/Meetings/Index"), ("My catalogue", "/Products/Index")],
            Visible(CommerceRole.Retailer));
        Assert.Equal([("Wholesalers", "/Commerce/Wholesalers"), ("Meetings", "/Meetings/Index"), ("Pipeline", "/Pipeline/Index"), ("Locations", "/Locations/Index")], Visible(CommerceRole.Salesperson));
        Assert.Equal(
            [("Browse", "/Catalogue/Index"), ("Buying groups", "/BuyingGroups/Index"), ("My orders", "/Orders/Index"),
                ("Local sharing", "/Listings/Index")],
            Visible(CommerceRole.Customer));

        static (string, string?)[] Visible(CommerceRole role) =>
            [.. RoleNavigation.VisibleEntriesFor(role).Select(item => (item.Label, item.Page))];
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
    [InlineData("/Pipeline/Details", "/Pipeline/Index", true)]
    [InlineData("/Locations/Details", "/Locations/Index", true)]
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

    [Theory]
    [InlineData(AlertKind.BulkPurchaseRequestReceived, "/Products/GroupRequests", "New bulk purchase request · Food club")]
    [InlineData(AlertKind.BulkPurchaseNoOffers, "/BuyingGroups/Details", "No seller offers were received in time · Food club")]
    [InlineData(AlertKind.BuyingGroupDissolved, "/BuyingGroups/Details", "The buying group was dissolved · Food club")]
    [InlineData(AlertKind.GroupOfferReceived, "/BuyingGroups/Details", "A seller submitted an offer · Food club")]
    [InlineData(AlertKind.GroupOfferRevised, "/BuyingGroups/Details", "A seller revised their offer · Food club")]
    [InlineData(AlertKind.BuyingGroupExpired, "/BuyingGroups/Details", "The buying group expired before reaching its target · Food club")]
    [InlineData(AlertKind.GroupVotingOpened, "/BuyingGroups/Details", "Seller offers are ready for your vote · Food club")]
    [InlineData(AlertKind.GroupOfferSelected, "/BuyingGroups/Details", "A winning seller offer was selected · Food club")]
    [InlineData(AlertKind.GroupCommitmentRequested, "/BuyingGroups/Details", "Confirm your commitment within 5 days · Food club")]
    [InlineData(AlertKind.GroupCommitmentExcluded, "/BuyingGroups/Details", "You were excluded after missing the commitment deadline · Food club")]
    [InlineData(AlertKind.GroupMoqShortfall, "/BuyingGroups/Details", "Group volume fell below the seller's MOQ · Food club")]
    [InlineData(AlertKind.GroupMoqShortfallSeller, "/Products/GroupRequests", "Committed group volume fell below your MOQ · Food club")]
    [InlineData(AlertKind.GroupOrderCreated, "/Products/GroupRequests", "New consolidated group order · Food club")]
    [InlineData(AlertKind.GroupOrderDispatched, "/BuyingGroups/Details", "Your group order has been dispatched · Food club")]
    [InlineData(AlertKind.GroupOrderDelivered, "/BuyingGroups/Details", "Your group order has been delivered · Food club")]
    [InlineData(AlertKind.GroupOrderCompleted, "/BuyingGroups/Details", "Your group order is complete — rate the seller · Food club")]
    [InlineData(AlertKind.GroupOrderCompletedSeller, "/Products/GroupRequests", "Group order complete — rate the buyers · Food club")]
    [InlineData(AlertKind.GroupOrderDisputeRaised, "/Products/GroupRequests", "A dispute was raised on a group order portion · Food club")]
    [InlineData(AlertKind.MeetingRequested, "/Meetings/Index", "A former member sent a meeting request representing Food club")]
    [InlineData(AlertKind.MeetingCancelled, "/Meetings/Index", "A former member cancelled a meeting request for Food club")]
    [InlineData(AlertKind.MeetingAccepted, "/Meetings/Index", "A former member accepted a meeting request · Food club")]
    [InlineData(AlertKind.MeetingDeclined, "/Meetings/Index", "A former member declined a meeting request · Food club")]
    [InlineData(AlertKind.MeetingRescheduled, "/Meetings/Index", "A former member proposed a new meeting time · Food club")]
    [InlineData(AlertKind.MeetingExpired, "/Meetings/Index", "A meeting request expired · Food club")]
    [InlineData(AlertKind.MeetingLogReminder, "/Meetings/Index", "Please log post-meeting notes · Food club")]
    public void Should_DescribeAndRouteBulkPurchaseAlerts(AlertKind kind, string expectedPage, string expectedText)
    {
        var alert = new AlertDto(
            Guid.NewGuid(), kind, Guid.NewGuid(), "Food club", null,
            new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), IsSeen: false);

        Assert.Equal(expectedPage, ActivityModel.PageFor(alert));
        Assert.Equal(expectedText, ActivityModel.Describe(alert));
    }
}
