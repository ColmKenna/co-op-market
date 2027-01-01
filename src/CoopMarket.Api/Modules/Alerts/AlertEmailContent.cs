using CoopMarket.Api.Modules.Alerts.Data;

namespace CoopMarket.Api.Modules.Alerts;

internal sealed record AlertEmailContentData(string Subject, string Body);

/// <summary>Classifies every <see cref="AlertKind" /> into an optional preference group (or mandatory) and formats its email.</summary>
internal static class AlertEmailContent
{
    /// <returns>The optional group that controls this alert, or <see langword="null" /> when the email is always sent.</returns>
    public static AlertEmailGroup? GroupFor(AlertKind kind) => kind switch
    {
        AlertKind.RequestReceived or
            AlertKind.RequestAccepted or
            AlertKind.RequestDeclined or
            AlertKind.RequestExpiring or
            AlertKind.RequestExpired or
            AlertKind.ListingChanged or
            AlertKind.ListingRemoved or
            AlertKind.MessageReceived or
            AlertKind.TermsProposed or
            AlertKind.SharingPaymentReceived or
            AlertKind.PayoutSetupNeeded or
            AlertKind.PayoutFailed or
            AlertKind.RefundStarted or
            AlertKind.TermsAgreed or
            AlertKind.ExchangeAbandoned or
            AlertKind.ExchangeCancelled or
            AlertKind.ListingClosed or
            AlertKind.MemberUnavailable or
            AlertKind.HandoverPlanned or
            AlertKind.HandoverPlanAgreed or
            AlertKind.ProjectCommitmentReceived or
            AlertKind.ProjectClosed or
            AlertKind.ProjectCancelled or
            AlertKind.ProjectWaitlistJoined or
            AlertKind.ProjectCommitmentWithdrawn or
            AlertKind.ProjectSpotOpened or
            AlertKind.ListingAvailableAgain => AlertEmailGroup.RequestsAndMessages,

        AlertKind.HandoverConfirmed or
            AlertKind.LoanStarted or
            AlertKind.ProduceCollected or
            AlertKind.LoanDueSoon or
            AlertKind.BorrowedOverdue or
            AlertKind.LentOverdue or
            AlertKind.ItemReturned or
            AlertKind.LoanExtended or
            AlertKind.LoanGivenUp or
            AlertKind.MoreTimeAsked or
            AlertKind.MoreTimeDeclined => AlertEmailGroup.LoansAndReturns,

        AlertKind.ReviewReceived or
            AlertKind.ProjectReviewReceived or
            AlertKind.VouchReceived => AlertEmailGroup.ReviewsAndVouches,

        AlertKind.ListingTakenDown or
            AlertKind.ReportUpheld or
            AlertKind.ReportDismissed or
            AlertKind.ClaimRaised or
            AlertKind.ClaimSettled or
            AlertKind.ClaimDisputed or
            AlertKind.ClaimWithdrawn or
            AlertKind.ClaimChanged or
            AlertKind.ClaimQuestion or
            AlertKind.ClaimDecided => AlertEmailGroup.ReportsAndClaims,

        AlertKind.AffiliationRequested or
            AlertKind.AffiliationAccepted or
            AlertKind.AffiliationDeclined or
            AlertKind.AffiliationEndedByWholesaler or
            AlertKind.BuyingGroupJoined or
            AlertKind.BulkPurchaseRequestReceived or
            AlertKind.BulkPurchaseNoOffers or
            AlertKind.BuyingGroupDissolved or
            AlertKind.GroupOfferReceived or
            AlertKind.GroupOfferRevised or
            AlertKind.BuyingGroupExpired or
            AlertKind.GroupVotingOpened or
            AlertKind.GroupOfferSelected or
            AlertKind.GroupCommitmentRequested or
            AlertKind.GroupCommitmentExcluded or
            AlertKind.GroupMoqShortfall or
            AlertKind.GroupMoqShortfallSeller or
            AlertKind.GroupOrderCreated or
            AlertKind.GroupOrderDispatched or
            AlertKind.GroupOrderDelivered or
            AlertKind.GroupOrderCompleted or
            AlertKind.GroupOrderCompletedSeller or
            AlertKind.GroupOrderDisputeRaised or
            AlertKind.MeetingRequested or
            AlertKind.MeetingCancelled or
            AlertKind.MeetingAccepted or
            AlertKind.MeetingDeclined or
            AlertKind.MeetingRescheduled or
            AlertKind.MeetingExpired or
            AlertKind.MeetingLogReminder or
            AlertKind.ProductProposedToRetailer or
            AlertKind.TerritoryUpdated or
            AlertKind.TerritoryAssigned or
            AlertKind.TerritoryUnassigned or
            AlertKind.LocationPrimaryAssigned or
            AlertKind.LocationPrimaryUnassigned or
            AlertKind.LocationSelfAssigned or
            AlertKind.LocationSelfAssignedOutOfTerritory or
            AlertKind.LocationAssignmentRemovedBySalesperson or
            AlertKind.BackInStock or
            AlertKind.LowStock or
            AlertKind.OrderReceived or
            AlertKind.OrderProcessing or
            AlertKind.OrderDispatched or
            AlertKind.OrderDelivered or
            AlertKind.OrderCancelled or
            AlertKind.PaymentRecorded or
            AlertKind.PaymentUndone or
            AlertKind.CreditNoteIssued or
            AlertKind.PaymentOverdue or
            AlertKind.HoldSuggested or
            AlertKind.ReceiptConfirmed or
            AlertKind.DisputeRaised or
            AlertKind.DisputeMessage or
            AlertKind.DisputeClosing or
            AlertKind.DisputeClosed or
            AlertKind.PurchaseWithdrawn or
            AlertKind.RatingAsked or
            AlertKind.AffiliationEndedBySalesperson => AlertEmailGroup.Business,

        AlertKind.DataDownloaded or
            AlertKind.AccountSuspended or
            AlertKind.AccountReinstated or
            AlertKind.MemberSuspended or
            AlertKind.WarningReceived or
            AlertKind.OwnListingTakenDown or
            AlertKind.OwnRatingTakenDown or
            AlertKind.VerificationApproved or
            AlertKind.VerificationRejected or
            AlertKind.VerificationExpired => null,

        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown alert kind.")
    };

    public static AlertEmailContentData Format(
        AlertKind kind, Guid subjectId, string title, string? actorName, string websiteUrl)
    {
        string baseUrl = websiteUrl.TrimEnd('/');
        string who = string.IsNullOrWhiteSpace(actorName) ? "A former member" : actorName;
        string summary = Describe(kind, title, who);
        string link = $"{baseUrl}{PathFor(kind, subjectId)}";
        string preferencesUrl = $"{baseUrl}/account/notifications";
        bool isMandatory = GroupFor(kind) is null;

        string footer = isMandatory
            ? $"""
               This is a security or account email, so it is always sent.
               You can manage your other email notification preferences at {preferencesUrl}
               """
            : $"You can turn off this type of email at {preferencesUrl}";

        string extra = kind == AlertKind.BuyingGroupExpired
            ? $"\nStart a new group with the same settings: {baseUrl}/buying-groups/new?from={subjectId}"
            : "";

        return new AlertEmailContentData(
            Subject: $"{summary} — coop-market",
            Body: $"""
                   {summary}

                   View details: {link}{extra}

                   {footer}
                   """);
    }

    private static string Describe(AlertKind kind, string title, string who) => kind switch
    {
        AlertKind.RequestReceived => $"{who} asked for your listing: {title}",
        AlertKind.RequestAccepted => $"{who} said yes to your request: {title}",
        AlertKind.RequestDeclined => $"{who} said no to your request: {title}",
        AlertKind.RequestExpiring => $"Your request is about to close without an answer: {title}",
        AlertKind.RequestExpired => $"Your request closed without an answer: {title}",
        AlertKind.ListingChanged => $"{who} changed a listing you asked for: {title}",
        AlertKind.ListingRemoved => $"{who} deleted a listing you asked for: {title}",
        AlertKind.MessageReceived => $"{who} wrote to you about: {title}",
        AlertKind.TermsProposed => $"{who} proposed terms for: {title}",
        AlertKind.SharingPaymentReceived => $"{who} paid for {title}",
        AlertKind.PayoutSetupNeeded => $"{who} paid for {title}. Set up payouts to get the money",
        AlertKind.PayoutFailed => "We can't get your money to your bank account. Check your payout details",
        AlertKind.RefundStarted => $"A refund is on its way for {title}",
        AlertKind.TermsAgreed => $"{who} accepted your terms for: {title}",
        AlertKind.ExchangeAbandoned => $"{who} decided not to go ahead with: {title}",
        AlertKind.ExchangeCancelled => $"{who} cancelled what you agreed about: {title}",
        AlertKind.HandoverConfirmed => $"{who} says this changed hands. Do you agree? {title}",
        AlertKind.LoanStarted => $"{who} confirmed the handover, so the loan has started: {title}",
        AlertKind.ProduceCollected => $"{who} confirmed that this was collected. You can review each other now: {title}",
        AlertKind.LoanDueSoon => $"You need to return this soon: {title}",
        AlertKind.BorrowedOverdue => $"You should have returned this by now: {title}",
        AlertKind.LentOverdue => $"You should have this back by now: {title}",
        AlertKind.ListingClosed => $"Someone else collected this, so your request closed: {title}",
        AlertKind.ItemReturned => $"{who} confirmed that it is back. You can review each other now: {title}",
        AlertKind.LoanExtended => $"{who} gave you more time to return this: {title}",
        AlertKind.MoreTimeAsked => $"{who} asks for more time to return this: {title}",
        AlertKind.MoreTimeDeclined => $"{who} can't give you more time to return this: {title}",
        AlertKind.HandoverPlanned => $"{who} suggests when and where to hand this over: {title}",
        AlertKind.HandoverPlanAgreed => $"{who} agreed when and where to hand this over: {title}",
        AlertKind.ReviewReceived => $"{who} reviewed you after: {title}",
        AlertKind.ListingTakenDown => $"We removed a listing you asked for: {title}",
        AlertKind.ReportUpheld => $"We acted on your report about {DescribeReported(title, who)}",
        AlertKind.ReportDismissed => $"We looked into your report about {DescribeReported(title, who)}",
        AlertKind.OwnListingTakenDown => $"We removed your listing: {title}",
        AlertKind.OwnRatingTakenDown => $"We removed {title}, which you wrote",
        AlertKind.WarningReceived => "You received a formal warning",
        AlertKind.VouchReceived => $"{who} vouches for you",
        AlertKind.DataDownloaded => "You downloaded a copy of your data. If it wasn't you, change your password",
        AlertKind.VerificationApproved => "You are verified now",
        AlertKind.VerificationRejected => "We couldn't verify you. See why",
        AlertKind.VerificationExpired => "We deleted your evidence before anyone checked it. Please send it again",
        AlertKind.MemberSuspended => $"{who} was suspended, but your loan carries on: {title}",
        AlertKind.MemberUnavailable => $"This closed, because {who} is no longer available: {title}",
        AlertKind.AccountSuspended => "Your account was suspended. See why",
        AlertKind.AccountReinstated => "Your account is no longer suspended",
        AlertKind.ClaimRaised => $"{who} raised a claim about something you borrowed. Please answer it: {title}",
        AlertKind.ClaimSettled => $"{who} accepted your claim, so it is settled: {title}",
        AlertKind.ClaimDisputed => $"{who} disagrees with your claim: {title}",
        AlertKind.ClaimWithdrawn => $"{who} withdrew the claim about: {title}",
        AlertKind.ClaimChanged => $"{who} changed what would settle the claim about: {title}",
        AlertKind.ClaimQuestion => $"A moderator has a question about a claim. Please answer it: {title}",
        AlertKind.ClaimDecided => $"A moderator decided the claim about: {title}",
        AlertKind.LoanGivenUp => $"{who} closed the loan, because this isn't coming back: {title}",
        AlertKind.BuyingGroupJoined => $"You joined the buying group · {title}",
        AlertKind.BulkPurchaseRequestReceived => $"New bulk purchase request · {title}",
        AlertKind.BulkPurchaseNoOffers => $"No seller offers were received in time · {title}",
        AlertKind.BuyingGroupDissolved => $"The buying group was dissolved · {title}",
        AlertKind.GroupOfferReceived => $"A seller submitted an offer · {title}",
        AlertKind.GroupOfferRevised => $"A seller revised their offer · {title}",
        AlertKind.BuyingGroupExpired => $"The buying group expired before reaching its target · {title}",
        AlertKind.GroupVotingOpened => $"Seller offers are ready for your vote · {title}",
        AlertKind.GroupOfferSelected => $"A winning seller offer was selected · {title}",
        AlertKind.GroupCommitmentRequested => $"Confirm your commitment within 5 days · {title}",
        AlertKind.GroupCommitmentExcluded => $"You were excluded after missing the commitment deadline · {title}",
        AlertKind.GroupMoqShortfall => $"Group volume fell below the seller's MOQ · {title}",
        AlertKind.GroupMoqShortfallSeller => $"Committed group volume fell below your MOQ · {title}",
        AlertKind.GroupOrderCreated => $"New consolidated group order · {title}",
        AlertKind.GroupOrderDispatched => $"Your group order has been dispatched · {title}",
        AlertKind.GroupOrderDelivered => $"Your group order has been delivered · {title}",
        AlertKind.GroupOrderCompleted => $"Your group order is complete — rate the seller · {title}",
        AlertKind.GroupOrderCompletedSeller => $"Group order complete — rate the buyers · {title}",
        AlertKind.GroupOrderDisputeRaised => $"A dispute was raised on a group order portion · {title}",
        AlertKind.MeetingRequested => $"{who} sent a meeting request representing {title}",
        AlertKind.MeetingCancelled => $"{who} cancelled a meeting request for {title}",
        AlertKind.MeetingAccepted => $"{who} accepted a meeting request · {title}",
        AlertKind.MeetingDeclined => $"{who} declined a meeting request · {title}",
        AlertKind.MeetingRescheduled => $"{who} proposed a new meeting time · {title}",
        AlertKind.MeetingExpired => $"A meeting request expired · {title}",
        AlertKind.MeetingLogReminder => $"Please log post-meeting notes · {title}",
        AlertKind.ProductProposedToRetailer => $"{who} shared a product with you · {title}",
        AlertKind.TerritoryUpdated => $"A territory you are assigned to was updated · {title}",
        AlertKind.TerritoryAssigned => $"You were assigned to territory · {title}",
        AlertKind.TerritoryUnassigned => $"You were removed from territory · {title}",
        AlertKind.LocationPrimaryAssigned => $"You were assigned as primary contact for location · {title}",
        AlertKind.LocationPrimaryUnassigned => $"You were unassigned as primary contact for location · {title}",
        AlertKind.LocationSelfAssigned => $"{who} added a location to their active call list · {title}",
        AlertKind.LocationSelfAssignedOutOfTerritory => $"{who} added an out-of-territory location to their active call list · {title}",
        AlertKind.LocationAssignmentRemovedBySalesperson => $"{who} removed a location from their active call list · {title}",
        AlertKind.BackInStock => $"Back in stock · {title}",
        AlertKind.LowStock => $"Low stock · {title}",
        AlertKind.OrderReceived => $"{who} placed an order with you: {title}",
        AlertKind.OrderProcessing or AlertKind.OrderDispatched or AlertKind.OrderDelivered or AlertKind.OrderCancelled
            or AlertKind.PaymentRecorded or AlertKind.PaymentUndone or AlertKind.CreditNoteIssued or AlertKind.PaymentOverdue
            or AlertKind.HoldSuggested or AlertKind.ReceiptConfirmed or AlertKind.DisputeRaised or AlertKind.DisputeMessage
            or AlertKind.DisputeClosing or AlertKind.DisputeClosed or AlertKind.PurchaseWithdrawn or AlertKind.RatingAsked => title,
        AlertKind.AffiliationRequested => $"{who} asked to represent {title}",
        AlertKind.AffiliationAccepted => $"{title} accepted your affiliation request",
        AlertKind.AffiliationDeclined => $"{title} declined your affiliation request",
        AlertKind.AffiliationEndedByWholesaler => $"{title} ended your affiliation",
        AlertKind.AffiliationEndedBySalesperson => $"{who} ended their affiliation with {title}",
        AlertKind.ProjectCommitmentReceived => $"{who} committed to help with your project: {title}",
        AlertKind.ProjectClosed => $"{who} closed the project. You can review each other now: {title}",
        AlertKind.ProjectReviewReceived => $"{who} reviewed you after the project: {title}",
        AlertKind.ProjectCancelled => $"{who} cancelled the project: {title}",
        AlertKind.ProjectWaitlistJoined => $"{who} joined the waiting list for your project: {title}",
        AlertKind.ProjectCommitmentWithdrawn => $"{who} withdrew from your project: {title}",
        AlertKind.ProjectSpotOpened => $"A volunteer place opened up on a project you are waiting for: {title}",
        AlertKind.ListingAvailableAgain => $"An item you registered interest in is available again: {title}",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown alert kind.")
    };

    private static string PathFor(AlertKind kind, Guid subjectId) => kind switch
    {
        AlertKind.BuyingGroupJoined or AlertKind.BulkPurchaseNoOffers or AlertKind.BuyingGroupDissolved
            or AlertKind.GroupOfferReceived or AlertKind.GroupOfferRevised or AlertKind.BuyingGroupExpired
            or AlertKind.GroupVotingOpened or AlertKind.GroupOfferSelected
            or AlertKind.GroupCommitmentRequested or AlertKind.GroupCommitmentExcluded
            or AlertKind.GroupMoqShortfall or AlertKind.GroupOrderDispatched
            or AlertKind.GroupOrderDelivered or AlertKind.GroupOrderCompleted => $"/buying-groups/{subjectId}",
        AlertKind.BulkPurchaseRequestReceived or AlertKind.GroupMoqShortfallSeller
            or AlertKind.GroupOrderCreated or AlertKind.GroupOrderCompletedSeller
            or AlertKind.GroupOrderDisputeRaised => "/products/group-requests",
        AlertKind.BackInStock => $"/catalogue/{subjectId}",
        AlertKind.LowStock => $"/products/{subjectId}/inventory",
        AlertKind.OrderReceived or AlertKind.OrderProcessing or AlertKind.OrderDispatched or AlertKind.OrderDelivered
            or AlertKind.OrderCancelled or AlertKind.PaymentRecorded or AlertKind.PaymentUndone or AlertKind.CreditNoteIssued
            or AlertKind.PaymentOverdue or AlertKind.HoldSuggested or AlertKind.ReceiptConfirmed or AlertKind.DisputeRaised or AlertKind.DisputeMessage
            or AlertKind.DisputeClosing or AlertKind.DisputeClosed or AlertKind.PurchaseWithdrawn or AlertKind.RatingAsked => $"/orders/{subjectId}",
        AlertKind.ListingChanged or AlertKind.ListingAvailableAgain => $"/listings/{subjectId}",
        AlertKind.ReportUpheld or AlertKind.ReportDismissed or AlertKind.OwnListingTakenDown or AlertKind.OwnRatingTakenDown
            or AlertKind.WarningReceived =>
            $"/reports/{subjectId}",
        AlertKind.VerificationApproved or AlertKind.VerificationRejected or AlertKind.VerificationExpired
            or AlertKind.VouchReceived => $"/members/{subjectId}",
        AlertKind.DataDownloaded => "/account/download",
        AlertKind.PayoutSetupNeeded or AlertKind.PayoutFailed => "/account/payouts",
        AlertKind.AccountSuspended or AlertKind.AccountReinstated => "/suspension",
        AlertKind.ClaimRaised or AlertKind.ClaimSettled or AlertKind.ClaimDisputed or AlertKind.ClaimWithdrawn
            or AlertKind.ClaimChanged or AlertKind.ClaimQuestion or AlertKind.ClaimDecided => $"/claims/{subjectId}",
        AlertKind.AffiliationRequested or AlertKind.AffiliationEndedBySalesperson => "/commerce/affiliations",
        AlertKind.AffiliationAccepted or AlertKind.AffiliationDeclined or AlertKind.AffiliationEndedByWholesaler
            or AlertKind.TerritoryUpdated or AlertKind.TerritoryAssigned or AlertKind.TerritoryUnassigned => "/commerce/wholesalers",
        AlertKind.LocationPrimaryAssigned or AlertKind.LocationPrimaryUnassigned => "/locations",
        AlertKind.LocationSelfAssigned or AlertKind.LocationSelfAssignedOutOfTerritory
            or AlertKind.LocationAssignmentRemovedBySalesperson => "/commerce/locations",
        AlertKind.MeetingRequested or AlertKind.MeetingCancelled or AlertKind.MeetingAccepted
            or AlertKind.MeetingDeclined or AlertKind.MeetingRescheduled or AlertKind.MeetingExpired
            or AlertKind.MeetingLogReminder or AlertKind.ProductProposedToRetailer => "/meetings",
        AlertKind.ProjectCommitmentReceived or AlertKind.ProjectClosed or AlertKind.ProjectReviewReceived or
            AlertKind.ProjectCancelled or AlertKind.ProjectWaitlistJoined or
            AlertKind.ProjectCommitmentWithdrawn or AlertKind.ProjectSpotOpened =>
            $"/projects/{subjectId}",
        _ => $"/requests/{subjectId}"
    };

    private static string DescribeReported(string title, string who) =>
        title.Length > 0 ? title : who;
}
