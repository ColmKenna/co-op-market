using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Moderation;

/// <summary>Claims about lent items, for moderators. The API refuses anyone else.</summary>
[Authorize]
public sealed class ClaimsModel(CoopMarketApiClient apiClient, TimeProvider clock) : PageModel
{
    [BindProperty(SupportsGet = true)] public bool Closed { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public ClaimQueueDto? Queue { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        ApiResult<ClaimQueueDto> result = await apiClient.GetClaimCasesAsync(Closed, PageNumber, cancellationToken);
        Queue = result.Value;
        return result.Status == HttpStatusCode.Forbidden ? RedirectToPage("/Account/AccessDenied") : Page();
    }

    public bool CanDecide(ClaimCaseSummaryDto claim) => CanDecide(claim, clock);

    public string Describe(ClaimCaseSummaryDto claim) => Describe(claim, clock);

    public static bool CanDecide(ClaimCaseSummaryDto claim, TimeProvider clock) =>
        claim.ClosedAtUtc is null && claim.DecidableAtUtc <= clock.GetUtcNow();

    /// <summary>How it stands, in a few words.</summary>
    public static string Describe(ClaimCaseSummaryDto claim, TimeProvider clock) => claim switch
    {
        { Status: ClaimStatus.Settled } => "Settled by the two members",
        { Status: ClaimStatus.Withdrawn } => "Withdrawn",
        { Decision: { } decision } => $"Decided: {Describe(decision, claim)}",
        _ when CanDecide(claim, clock) => claim.Status == ClaimStatus.Waiting ? "No answer from the borrower. Ready to decide" : "Ready to decide",
        { Status: ClaimStatus.Waiting } => $"The borrower can answer until {IrishTime.Describe(claim.DecidableAtUtc)}",
        _ => $"Waiting for an answer to a question until {IrishTime.Describe(claim.DecidableAtUtc)}"
    };

    public static string Describe(ClaimKind kind) => kind switch
    {
        ClaimKind.Damaged => "damaged it",
        ClaimKind.Lost => "lost it",
        _ => "hasn't returned it"
    };

    public static string Describe(ClaimDecision decision, ClaimCaseSummaryDto claim) => decision switch
    {
        ClaimDecision.BorrowerResponsible => $"{claim.Borrower} is responsible",
        ClaimDecision.OwnerAtFault => $"{claim.Owner} is at fault",
        _ => "nobody is at fault"
    };
}
