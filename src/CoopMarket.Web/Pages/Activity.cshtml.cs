using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

/// <summary>Everything that needs the member's attention. Showing an alert here counts as seeing it.</summary>
[Authorize]
public sealed class ActivityModel(
    CoopMarketApiClient apiClient,
    UnseenAlerts unseenAlerts,
    MemberRequests memberRequests) : PageModel
{
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public AlertsDto? Activity { get; private set; }
    public IReadOnlyList<RequestSummaryDto> Requests { get; private set; } = [];
    public IReadOnlyList<ListingInterestDto> Interests { get; private set; } = [];
    public bool ApiFailed { get; private set; }
    public bool CanModerate { get; private set; }
    public bool IsAdministrator { get; private set; }

    /// <summary>Whether a moderator has to step in, so that a member gets their money back.</summary>
    public bool HasFailedRefunds { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!User.TryGetDisplayName(out string displayName))
            return RedirectToPage("/Index");

        PageNumber = PageNumberClamp.Clamp(PageNumber);
        // Someone may arrive here straight after joining, before they have a profile.
        await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        Task<AlertsDto?> alertsTask = LoadAlertsAndMarkSeenAsync(cancellationToken);
        Task<ApiResult<RequestSummaryDto[]>> requestsTask = memberRequests.GetAllAsync(cancellationToken);
        Task<ApiResult<ListingInterestDto[]>> interestsTask = apiClient.GetListingInterestsAsync(cancellationToken);
        Task<ApiResult<AccountDto>> accountTask = apiClient.GetAccountAsync(cancellationToken);

        await Task.WhenAll(alertsTask, requestsTask, interestsTask, accountTask);

        Activity = await alertsTask;
        RequestSummaryDto[]? requests = (await requestsTask).Value;
        Requests = requests ?? [];
        Interests = (await interestsTask).Value ?? [];
        ApiFailed = Activity is null || requests is null;
        AccountDto? account = (await accountTask).Value;
        CanModerate = account is { CanModerate: true };
        IsAdministrator = account is { IsAdministrator: true };
        HasFailedRefunds = CanModerate &&
                           (await apiClient.GetFailedRefundsAsync(page: 1, cancellationToken)).Value is { Refunds.Count: > 0 };
        return Page();
    }

    public async Task<IActionResult> OnPostWithdrawInterestAsync(Guid listingId, CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await apiClient.WithdrawInterestAsync(listingId, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage(new { pageNumber = PageNumber > 1 ? PageNumber : (int?)null });

        await OnGetAsync(cancellationToken);
        ApiFailed = true;
        return Page();
    }

    private async Task<AlertsDto?> LoadAlertsAndMarkSeenAsync(CancellationToken cancellationToken)
    {
        AlertsDto? alerts = (await apiClient.GetAlertsAsync(PageNumber, cancellationToken)).Value;
        Guid[] unseen = [.. (alerts?.Urgent ?? []).Concat(alerts?.Alerts ?? []).Where(alert => !alert.IsSeen).Select(alert => alert.Id)];
        if (unseen.Length > 0)
        {
            await apiClient.MarkAlertsSeenAsync(unseen, cancellationToken);
            unseenAlerts.Invalidate(User);
        }
        return alerts;
    }

    public static string Describe(AlertDto alert)
    {
        string who = alert.ActorName ?? "A former member";
        return alert.Kind switch
        {
            AlertKind.RequestReceived => $"{who} asked for your listing: {alert.Title}",
            AlertKind.RequestAccepted => $"{who} said yes to your request: {alert.Title}",
            AlertKind.RequestDeclined => $"{who} said no to your request: {alert.Title}",
            AlertKind.RequestExpiring => $"Your request is about to close without an answer: {alert.Title}",
            AlertKind.RequestExpired => $"Your request closed without an answer: {alert.Title}",
            AlertKind.ListingChanged => $"{who} changed a listing you asked for: {alert.Title}",
            AlertKind.ListingRemoved => $"{who} deleted a listing you asked for: {alert.Title}",
            AlertKind.MessageReceived => $"{who} wrote to you about: {alert.Title}",
            AlertKind.TermsProposed => $"{who} proposed terms for: {alert.Title}",
            AlertKind.SharingPaymentReceived => $"{who} paid for {alert.Title}",
            AlertKind.PayoutSetupNeeded => $"{who} paid for {alert.Title}. Set up payouts to get the money",
            AlertKind.PayoutFailed => "We can't get your money to your bank account. Check your payout details",
            AlertKind.RefundStarted => $"A refund is on its way for {alert.Title}",
            AlertKind.TermsAgreed => $"{who} accepted your terms for: {alert.Title}",
            AlertKind.ExchangeAbandoned => $"{who} decided not to go ahead with: {alert.Title}",
            AlertKind.ExchangeCancelled => $"{who} cancelled what you agreed about: {alert.Title}",
            AlertKind.HandoverConfirmed => $"{who} says this changed hands. Do you agree? {alert.Title}",
            AlertKind.LoanStarted => $"{who} confirmed the handover, so the loan has started: {alert.Title}",
            AlertKind.ProduceCollected => $"{who} confirmed that this was collected. You can review each other now: {alert.Title}",
            AlertKind.LoanDueSoon => $"You need to return this soon: {alert.Title}",
            AlertKind.BorrowedOverdue => $"You should have returned this by now: {alert.Title}",
            AlertKind.LentOverdue => $"You should have this back by now: {alert.Title}",
            AlertKind.ListingClosed => $"Someone else collected this, so your request closed: {alert.Title}",
            AlertKind.ItemReturned => $"{who} confirmed that it is back. You can review each other now: {alert.Title}",
            AlertKind.LoanExtended => $"{who} gave you more time to return this: {alert.Title}",
            AlertKind.MoreTimeAsked => $"{who} asks for more time to return this: {alert.Title}",
            AlertKind.MoreTimeDeclined => $"{who} can't give you more time to return this: {alert.Title}",
            AlertKind.HandoverPlanned => $"{who} suggests when and where to hand this over: {alert.Title}",
            AlertKind.HandoverPlanAgreed => $"{who} agreed when and where to hand this over: {alert.Title}",
            AlertKind.ReviewReceived => $"{who} reviewed you after: {alert.Title}",
            AlertKind.ListingTakenDown => $"We removed a listing you asked for: {alert.Title}",
            AlertKind.ReportUpheld => $"We acted on your report about {DescribeReported(alert)}",
            AlertKind.ReportDismissed => $"We looked into your report about {DescribeReported(alert)}",
            AlertKind.OwnListingTakenDown => $"We removed your listing: {alert.Title}",
            AlertKind.OwnRatingTakenDown => $"We removed {alert.Title}, which you wrote",
            AlertKind.WarningReceived => "You received a formal warning",
            AlertKind.VouchReceived => $"{who} vouches for you",
            AlertKind.DataDownloaded => "You downloaded a copy of your data. If it wasn't you, change your password",
            AlertKind.VerificationApproved => "You are verified now",
            AlertKind.VerificationRejected => "We couldn't verify you. See why",
            AlertKind.VerificationExpired => "We deleted your evidence before anyone checked it. Please send it again",
            AlertKind.MemberSuspended => $"{who} was suspended, but your loan carries on: {alert.Title}",
            AlertKind.MemberUnavailable => $"This closed, because {who} is no longer available: {alert.Title}",
            AlertKind.AccountSuspended => "Your account was suspended. See why",
            AlertKind.AccountReinstated => "Your account is no longer suspended",
            AlertKind.ClaimRaised => $"{who} raised a claim about something you borrowed. Please answer it: {alert.Title}",
            AlertKind.ClaimSettled => $"{who} accepted your claim, so it is settled: {alert.Title}",
            AlertKind.ClaimDisputed => $"{who} disagrees with your claim: {alert.Title}",
            AlertKind.ClaimWithdrawn => $"{who} withdrew the claim about: {alert.Title}",
            AlertKind.ClaimChanged => $"{who} changed what would settle the claim about: {alert.Title}",
            AlertKind.ClaimQuestion => $"A moderator has a question about a claim. Please answer it: {alert.Title}",
            AlertKind.ClaimDecided => $"A moderator decided the claim about: {alert.Title}",
            AlertKind.LoanGivenUp => $"{who} closed the loan, because this isn't coming back: {alert.Title}",
            AlertKind.BuyingGroupJoined => $"You joined the buying group · {alert.Title}",
            AlertKind.BulkPurchaseRequestReceived => $"New bulk purchase request · {alert.Title}",
            AlertKind.BulkPurchaseNoOffers => $"No seller offers were received in time · {alert.Title}",
            AlertKind.BuyingGroupDissolved => $"The buying group was dissolved · {alert.Title}",
            AlertKind.GroupOfferReceived => $"A seller submitted an offer · {alert.Title}",
            AlertKind.GroupOfferRevised => $"A seller revised their offer · {alert.Title}",
            AlertKind.BuyingGroupExpired => $"The buying group expired before reaching its target · {alert.Title}",
            AlertKind.GroupVotingOpened => $"Seller offers are ready for your vote · {alert.Title}",
            AlertKind.GroupOfferSelected => $"A winning seller offer was selected · {alert.Title}",
            AlertKind.GroupCommitmentRequested => $"Confirm your commitment within 5 days · {alert.Title}",
            AlertKind.GroupCommitmentExcluded => $"You were excluded after missing the commitment deadline · {alert.Title}",
            AlertKind.GroupMoqShortfall => $"Group volume fell below the seller's MOQ · {alert.Title}",
            AlertKind.GroupMoqShortfallSeller => $"Committed group volume fell below your MOQ · {alert.Title}",
            AlertKind.GroupOrderCreated => $"New consolidated group order · {alert.Title}",
            AlertKind.GroupOrderDispatched => $"Your group order has been dispatched · {alert.Title}",
            AlertKind.GroupOrderDelivered => $"Your group order has been delivered · {alert.Title}",
            AlertKind.GroupOrderCompleted => $"Your group order is complete — rate the seller · {alert.Title}",
            AlertKind.GroupOrderCompletedSeller => $"Group order complete — rate the buyers · {alert.Title}",
            AlertKind.GroupOrderDisputeRaised => $"A dispute was raised on a group order portion · {alert.Title}",
            AlertKind.MeetingRequested => $"{who} sent a meeting request representing {alert.Title}",
            AlertKind.MeetingCancelled => $"{who} cancelled a meeting request for {alert.Title}",
            AlertKind.MeetingAccepted => $"{who} accepted a meeting request · {alert.Title}",
            AlertKind.MeetingDeclined => $"{who} declined a meeting request · {alert.Title}",
            AlertKind.MeetingRescheduled => $"{who} proposed a new meeting time · {alert.Title}",
            AlertKind.MeetingExpired => $"A meeting request expired · {alert.Title}",
            AlertKind.MeetingLogReminder => $"Please log post-meeting notes · {alert.Title}",
            AlertKind.ProductProposedToRetailer => $"{who} shared a product with you · {alert.Title}",
            AlertKind.TerritoryUpdated => $"A territory you are assigned to was updated · {alert.Title}",
            AlertKind.TerritoryAssigned => $"You were assigned to territory · {alert.Title}",
            AlertKind.TerritoryUnassigned => $"You were removed from territory · {alert.Title}",
            AlertKind.LocationPrimaryAssigned => $"You were assigned as primary contact for location · {alert.Title}",
            AlertKind.LocationPrimaryUnassigned => $"You were unassigned as primary contact for location · {alert.Title}",
            AlertKind.LocationSelfAssigned => $"{who} added a location to their active call list · {alert.Title}",
            AlertKind.LocationSelfAssignedOutOfTerritory => $"{who} added an out-of-territory location to their active call list · {alert.Title}",
            AlertKind.LocationAssignmentRemovedBySalesperson => $"{who} removed a location from their active call list · {alert.Title}",
            AlertKind.BackInStock => $"Back in stock · {alert.Title}",
            AlertKind.LowStock => $"Low stock · {alert.Title}",
            AlertKind.OrderReceived => $"{who} placed an order with you: {alert.Title}",
            AlertKind.AffiliationRequested => $"{who} asked to represent {alert.Title}",
            AlertKind.AffiliationAccepted => $"{alert.Title} accepted your affiliation request",
            AlertKind.AffiliationDeclined => $"{alert.Title} declined your affiliation request",
            AlertKind.AffiliationEndedByWholesaler => $"{alert.Title} ended your affiliation",
            AlertKind.AffiliationEndedBySalesperson => $"{who} ended their affiliation with {alert.Title}",
            AlertKind.ProjectCommitmentReceived => $"{who} committed to help with your project: {alert.Title}",
            AlertKind.ProjectClosed => $"{who} closed the project. You can review each other now: {alert.Title}",
            AlertKind.ProjectReviewReceived => $"{who} reviewed you after the project: {alert.Title}",
            AlertKind.ProjectCancelled => $"{who} cancelled the project: {alert.Title}",
            AlertKind.ProjectWaitlistJoined => $"{who} joined the waiting list for your project: {alert.Title}",
            AlertKind.ProjectCommitmentWithdrawn => $"{who} withdrew from your project: {alert.Title}",
            AlertKind.ProjectSpotOpened => $"A volunteer place opened up on a project you are waiting for: {alert.Title}",
            AlertKind.ListingAvailableAgain => $"An item you registered interest in is available again: {alert.Title}",
            _ => alert.Title
        };
    }

    private static string DescribeReported(AlertDto alert) =>
        alert.Title.Length > 0 ? alert.Title : alert.ActorName ?? "a former member";

    /// <summary>How a current request stands.</summary>
    public static string Describe(RequestSummaryDto request)
    {
        string who = request.MemberName ?? "A former member";
        if (request.Status != RequestStatus.Accepted)
            return request.IsYours ? $"Waiting for {who} to answer" : $"{who} is waiting for your answer";

        return request switch
        {
            { HasOpenClaim: true } => request.IsYours ? $"{who} raised a claim about it" : $"You raised a claim against {who}",
            { ExchangeStatus: ExchangeStatus.OnLoan, DueOn: { } due } =>
                (request.IsYours ? $"Borrowed from {who}" : $"Lent to {who}") +
                (request.IsOverdue ? $". Overdue since {IrishTime.Describe(due)}" : $" until {IrishTime.Describe(due)}"),
            { ExchangeStatus: ExchangeStatus.Agreed } => $"You and {who} agreed terms",
            _ => $"You and {who} are agreeing terms"
        };
    }

    /// <summary>The page that an alert is about.</summary>
    public static string PageFor(AlertDto alert) =>
        alert.Kind switch
        {
            AlertKind.BuyingGroupJoined or AlertKind.BulkPurchaseNoOffers or AlertKind.BuyingGroupDissolved
                or AlertKind.GroupOfferReceived or AlertKind.GroupOfferRevised or AlertKind.BuyingGroupExpired
                or AlertKind.GroupVotingOpened or AlertKind.GroupOfferSelected
                or AlertKind.GroupCommitmentRequested or AlertKind.GroupCommitmentExcluded
                or AlertKind.GroupMoqShortfall or AlertKind.GroupOrderDispatched
                or AlertKind.GroupOrderDelivered or AlertKind.GroupOrderCompleted => "/BuyingGroups/Details",
            AlertKind.BulkPurchaseRequestReceived or AlertKind.GroupMoqShortfallSeller
                or AlertKind.GroupOrderCreated or AlertKind.GroupOrderCompletedSeller
                or AlertKind.GroupOrderDisputeRaised => "/Products/GroupRequests",
            AlertKind.BackInStock => "/Catalogue/Details",
            AlertKind.LowStock => "/Products/Inventory",
            AlertKind.OrderReceived or AlertKind.OrderProcessing or AlertKind.OrderDispatched or AlertKind.OrderDelivered
                or AlertKind.OrderCancelled or AlertKind.PaymentRecorded or AlertKind.PaymentUndone or AlertKind.CreditNoteIssued
                or AlertKind.PaymentOverdue or AlertKind.HoldSuggested or AlertKind.ReceiptConfirmed or AlertKind.DisputeRaised or AlertKind.DisputeMessage
                or AlertKind.DisputeClosing or AlertKind.DisputeClosed or AlertKind.PurchaseWithdrawn or AlertKind.RatingAsked => "/Orders/Details",
            AlertKind.ListingChanged or AlertKind.ListingAvailableAgain => "/Listings/Details",
            AlertKind.ReportUpheld or AlertKind.ReportDismissed or AlertKind.OwnListingTakenDown or AlertKind.OwnRatingTakenDown
                or AlertKind.WarningReceived =>
                "/Reports/Details",
            AlertKind.VerificationApproved or AlertKind.VerificationRejected or AlertKind.VerificationExpired
                or AlertKind.VouchReceived => "/Members/Profile",
            AlertKind.DataDownloaded => "/Account/Download",
            AlertKind.PayoutSetupNeeded or AlertKind.PayoutFailed => "/Account/Payouts",
            AlertKind.AccountSuspended or AlertKind.AccountReinstated => "/Suspension",
            AlertKind.ClaimRaised or AlertKind.ClaimSettled or AlertKind.ClaimDisputed or AlertKind.ClaimWithdrawn
                or AlertKind.ClaimChanged or AlertKind.ClaimQuestion or AlertKind.ClaimDecided => "/Claims/Details",
            AlertKind.AffiliationRequested or AlertKind.AffiliationEndedBySalesperson => "/Commerce/Affiliations",
            AlertKind.AffiliationAccepted or AlertKind.AffiliationDeclined or AlertKind.AffiliationEndedByWholesaler
                or AlertKind.TerritoryUpdated or AlertKind.TerritoryAssigned or AlertKind.TerritoryUnassigned => "/Commerce/Wholesalers",
            AlertKind.LocationPrimaryAssigned or AlertKind.LocationPrimaryUnassigned => "/Locations/Index",
            AlertKind.LocationSelfAssigned or AlertKind.LocationSelfAssignedOutOfTerritory
                or AlertKind.LocationAssignmentRemovedBySalesperson => "/Commerce/Locations",
            AlertKind.MeetingRequested or AlertKind.MeetingCancelled or AlertKind.MeetingAccepted
                or AlertKind.MeetingDeclined or AlertKind.MeetingRescheduled or AlertKind.MeetingExpired
                or AlertKind.MeetingLogReminder or AlertKind.ProductProposedToRetailer => "/Meetings/Index",
            AlertKind.ProjectCommitmentReceived or AlertKind.ProjectClosed or AlertKind.ProjectReviewReceived or
                AlertKind.ProjectCancelled or AlertKind.ProjectWaitlistJoined or
                AlertKind.ProjectCommitmentWithdrawn or AlertKind.ProjectSpotOpened =>
                "/Projects/Details",
            _ => "/Requests/Details"
        };
}
