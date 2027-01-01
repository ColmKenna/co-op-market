using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class AlertEmailTests
{
    public static TheoryData<AlertKind> AllAlertKinds => new(Enum.GetValues<AlertKind>());

    [Fact]
    public void Should_KeepMandatoryAlertsOutsideOptionalGroups()
    {
        AlertKind[] mandatory =
        [
            AlertKind.DataDownloaded,
            AlertKind.AccountSuspended,
            AlertKind.AccountReinstated,
            AlertKind.MemberSuspended,
            AlertKind.WarningReceived,
            AlertKind.OwnListingTakenDown,
            AlertKind.VerificationApproved,
            AlertKind.VerificationRejected,
            AlertKind.VerificationExpired
        ];

        foreach (AlertKind kind in mandatory)
            Assert.Null(AlertEmailContent.GroupFor(kind));
    }

    [Theory]
    [MemberData(nameof(AllAlertKinds))]
    public void Should_ClassifyAndFormatEveryAlertKind_WithPreferencesLink(AlertKind kind)
    {
        AlertEmailGroup? group = AlertEmailContent.GroupFor(kind);
        Guid subjectId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        AlertEmailContentData formatted = AlertEmailContent.Format(
            kind, subjectId, "Ladder", "Ally", "https://coop-market.example/");

        // Keep the retired brand out of source while retaining the negative regression checks.
        const string retiredBrand = "ag" + "ora";
        Assert.NotEmpty(formatted.Subject);
        Assert.Contains("coop-market", formatted.Subject);
        Assert.Contains("https://coop-market.example/", formatted.Body);
        Assert.Contains("https://coop-market.example/account/notifications", formatted.Body);
        Assert.DoesNotContain(retiredBrand, formatted.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(retiredBrand, formatted.Body, StringComparison.OrdinalIgnoreCase);

        if (group is null)
            Assert.Contains("always sent", formatted.Body);
        else
            Assert.Contains("You can turn off this type of email", formatted.Body);
    }

    [Fact]
    public void Should_UseBusinessPreferenceAndProductLinkForRestock()
    {
        Guid productId = Guid.NewGuid();
        Assert.Equal(AlertEmailGroup.Business, AlertEmailContent.GroupFor(AlertKind.BackInStock));
        var email = AlertEmailContent.Format(AlertKind.BackInStock, productId, "Carrots", null, "https://coop-market.example");
        Assert.Equal("Back in stock · Carrots — coop-market", email.Subject);
        Assert.Contains($"https://coop-market.example/catalogue/{productId}", email.Body);
    }

    [Fact]
    public void Should_LinkJoinConfirmationToTheBuyingGroup()
    {
        Guid group = Guid.NewGuid();
        Assert.Equal(AlertEmailGroup.Business, AlertEmailContent.GroupFor(AlertKind.BuyingGroupJoined));
        var email = AlertEmailContent.Format(AlertKind.BuyingGroupJoined, group, "Food club", null, "https://coop-market.example");
        Assert.Contains("You joined the buying group · Food club", email.Subject);
        Assert.Contains($"https://coop-market.example/buying-groups/{group}", email.Body);
    }

    [Theory]
    [InlineData(AlertKind.BulkPurchaseRequestReceived, "New bulk purchase request · Food club", "/products/group-requests")]
    [InlineData(AlertKind.BulkPurchaseNoOffers, "No seller offers were received in time · Food club", "/buying-groups/")]
    [InlineData(AlertKind.BuyingGroupDissolved, "The buying group was dissolved · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupOfferReceived, "A seller submitted an offer · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupOfferRevised, "A seller revised their offer · Food club", "/buying-groups/")]
    [InlineData(AlertKind.BuyingGroupExpired, "The buying group expired before reaching its target · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupVotingOpened, "Seller offers are ready for your vote · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupOfferSelected, "A winning seller offer was selected · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupCommitmentRequested, "Confirm your commitment within 5 days · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupCommitmentExcluded, "You were excluded after missing the commitment deadline · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupMoqShortfall, "Group volume fell below the seller's MOQ · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupMoqShortfallSeller, "Committed group volume fell below your MOQ · Food club", "/products/group-requests")]
    [InlineData(AlertKind.GroupOrderCreated, "New consolidated group order · Food club", "/products/group-requests")]
    [InlineData(AlertKind.GroupOrderDispatched, "Your group order has been dispatched · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupOrderDelivered, "Your group order has been delivered · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupOrderCompleted, "Your group order is complete — rate the seller · Food club", "/buying-groups/")]
    [InlineData(AlertKind.GroupOrderCompletedSeller, "Group order complete — rate the buyers · Food club", "/products/group-requests")]
    [InlineData(AlertKind.GroupOrderDisputeRaised, "A dispute was raised on a group order portion · Food club", "/products/group-requests")]
    public void Should_RouteBulkPurchaseAlertsToBusinessGroup(AlertKind kind, string expectedSubject, string expectedPath)
    {
        Guid subjectId = Guid.NewGuid();
        Assert.Equal(AlertEmailGroup.Business, AlertEmailContent.GroupFor(kind));
        var email = AlertEmailContent.Format(kind, subjectId, "Food club", null, "https://coop-market.example");
        Assert.Contains(expectedSubject, email.Subject);
        Assert.Contains(
            expectedPath.EndsWith('/')
                ? $"https://coop-market.example{expectedPath}{subjectId}"
                : $"https://coop-market.example{expectedPath}",
            email.Body);
        if (kind == AlertKind.BuyingGroupExpired)
            Assert.Contains($"https://coop-market.example/buying-groups/new?from={subjectId}", email.Body);
    }

    [Fact]
    public void Should_HandleMissingActorName_Gracefully()
    {
        AlertEmailContentData formatted = AlertEmailContent.Format(
            AlertKind.RequestReceived, Guid.NewGuid(), "Ladder", actorName: null, "https://coop-market.example");

        Assert.Contains("A former member", formatted.Body);
    }

    [Theory]
    [InlineData(AlertKind.ProjectCommitmentReceived, AlertEmailGroup.RequestsAndMessages)]
    [InlineData(AlertKind.ProjectClosed, AlertEmailGroup.RequestsAndMessages)]
    [InlineData(AlertKind.ProjectReviewReceived, AlertEmailGroup.ReviewsAndVouches)]
    [InlineData(AlertKind.ProjectCancelled, AlertEmailGroup.RequestsAndMessages)]
    [InlineData(AlertKind.ProjectWaitlistJoined, AlertEmailGroup.RequestsAndMessages)]
    [InlineData(AlertKind.ProjectCommitmentWithdrawn, AlertEmailGroup.RequestsAndMessages)]
    [InlineData(AlertKind.ProjectSpotOpened, AlertEmailGroup.RequestsAndMessages)]
    public void Should_RouteProjectAlertsToProjectPageAndGroup(AlertKind kind, AlertEmailGroup expectedGroup)
    {
        Guid projectId = Guid.NewGuid();
        Assert.Equal(expectedGroup, AlertEmailContent.GroupFor(kind));
        AlertEmailContentData email = AlertEmailContent.Format(
            kind, projectId, "Garden clean-up", "Ally", "https://coop-market.example");
        Assert.Contains($"https://coop-market.example/projects/{projectId}", email.Body);
        Assert.Contains("Garden clean-up", email.Subject);
    }

    [Fact]
    public void Should_RouteListingAvailableAgainAlertToListingPage()
    {
        Guid listingId = Guid.NewGuid();
        Assert.Equal(AlertEmailGroup.RequestsAndMessages, AlertEmailContent.GroupFor(AlertKind.ListingAvailableAgain));
        AlertEmailContentData email = AlertEmailContent.Format(
            AlertKind.ListingAvailableAgain, listingId, "Ladder", "Ally", "https://coop-market.example");
        Assert.Contains($"https://coop-market.example/listings/{listingId}", email.Body);
        Assert.Contains("Ladder", email.Subject);
    }
}
