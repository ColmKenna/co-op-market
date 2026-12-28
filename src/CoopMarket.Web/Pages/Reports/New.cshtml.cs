using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Reports;

[Authorize]
public sealed class NewModel(CoopMarketApiClient apiClient) : PageModel
{
    public static readonly IReadOnlyList<(ReportReason Reason, string Name)> Reasons =
    [
        (ReportReason.Unsafe, "It is unsafe"), (ReportReason.Dishonest, "It is dishonest"),
        (ReportReason.Inappropriate, "It is inappropriate"), (ReportReason.Other, "Something else")
    ];

    /// <summary>Made with the form, so that sending it twice makes one report.</summary>
    [BindProperty] public Guid Id { get; set; }

    [BindProperty(SupportsGet = true)] public ReportSubject Type { get; set; }

    /// <summary>The listing, the member's profile, the request that led to the conversation, or the rating.</summary>
    [BindProperty(SupportsGet = true)] public Guid About { get; set; }

    [BindProperty] public ReportReason? Reason { get; set; }
    [BindProperty] public string? Details { get; set; }

    public bool ApiFailed { get; private set; }

    /// <summary>Whether it no longer exists, or is the member's own.</summary>
    public bool CannotReport { get; private set; }

    public string Subject => Type switch
    {
        ReportSubject.Listing => "listing",
        ReportSubject.Member => "member",
        ReportSubject.Rating => "rating",
        _ => "conversation"
    };

    /// <summary>The page that shows what is reported, or null when it is on more than one.</summary>
    public string? SubjectPage => Type switch
    {
        ReportSubject.Listing => "/Listings/Details",
        ReportSubject.Member => "/Members/Profile",
        ReportSubject.Rating => null,
        _ => "/Requests/Details"
    };

    public IActionResult OnGet()
    {
        if (!ModelState.IsValid || About == Guid.Empty)
            return NotFound();
        // An account without a public name has no profile to report from.
        if (!User.HasDisplayName())
            return RedirectToPage("/Index");

        Id = Guid.NewGuid();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!User.TryGetDisplayName(out string displayName))
            return RedirectToPage("/Index");

        // The API says what is missing.
        ModelState.Clear();
        await apiClient.EnsureOwnProfileAsync(displayName, cancellationToken);
        ApiResult<ReportReceivedDto> result = await apiClient.SendReportAsync(Id, Type, About, Reason, Details, cancellationToken);
        if (result.Value is { } received)
            return RedirectToPage("/Reports/Details", new { id = received.CaseId });
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        CannotReport = result.Status is HttpStatusCode.NotFound or HttpStatusCode.Conflict;
        ApiFailed = !CannotReport && !ModelState.AddErrors(result);
        return Page();
    }
}
