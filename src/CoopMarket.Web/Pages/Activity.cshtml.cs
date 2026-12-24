using System.Security.Claims;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages;

/// <summary>Everything that needs the member's attention. Showing an alert here counts as seeing it.</summary>
[Authorize]
public sealed class ActivityModel(CoopMarketApiClient apiClient) : PageModel
{
    private const int LastPage = 1000;

    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public AlertsDto? Activity { get; private set; }
    public IReadOnlyList<RequestSummaryDto> Requests { get; private set; } = [];
    public bool ApiFailed { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("nickname") is not { Length: > 0 } displayName)
            return RedirectToPage("/Index");

        PageNumber = Math.Clamp(PageNumber, 1, LastPage);
        // Someone may arrive here straight after joining, before they have a profile.
        await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        Activity = (await apiClient.GetAlertsAsync(PageNumber, cancellationToken)).Value;
        RequestSummaryDto[]? requests = (await apiClient.GetRequestsAsync(listingId: null, cancellationToken)).Value;
        Requests = requests ?? [];
        ApiFailed = Activity is null || requests is null;

        Guid[] unseen = [.. (Activity?.Urgent ?? []).Concat(Activity?.Alerts ?? []).Where(alert => !alert.IsSeen).Select(alert => alert.Id)];
        if (unseen.Length > 0)
            await apiClient.MarkAlertsSeenAsync(unseen, cancellationToken);
        return Page();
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
            AlertKind.TermsAgreed => $"{who} accepted your terms for: {alert.Title}",
            AlertKind.ExchangeAbandoned => $"{who} decided not to go ahead with: {alert.Title}",
            AlertKind.ExchangeCancelled => $"{who} cancelled what you agreed about: {alert.Title}",
            _ => alert.Title
        };
    }

    /// <summary>The page that an alert is about.</summary>
    public static string PageFor(AlertDto alert) =>
        alert.Kind == AlertKind.ListingChanged ? "/Listings/Details" : "/Requests/Details";
}
