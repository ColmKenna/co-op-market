using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Moderation;

/// <summary>What members reported, for moderators. The API refuses anyone else.</summary>
[Authorize]
public sealed class IndexModel(CoopMarketApiClient apiClient, TimeProvider clock) : PageModel
{
    [BindProperty(SupportsGet = true)] public bool Closed { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public QueueDto? Queue { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = PageNumberClamp.Clamp(PageNumber);
        ApiResult<QueueDto> result = await apiClient.GetCasesAsync(Closed, PageNumber, cancellationToken);
        Queue = result.Value;
        return result.Status == HttpStatusCode.Forbidden ? RedirectToPage("/Account/AccessDenied") : Page();
    }

    public string DescribeAge(DateTimeOffset openedAt) => (int)(clock.GetUtcNow() - openedAt).TotalDays switch
    {
        <= 0 => "Reported today",
        1 => "Waiting for 1 day",
        var days => $"Waiting for {days} days"
    };

    public static string Describe(CaseSummaryDto reported)
    {
        string who = reported.MemberName ?? "a former member";
        return reported.SubjectType switch
        {
            ReportSubject.Listing => $"Listing by {who}: {reported.Title}",
            ReportSubject.Member => $"Member: {who}",
            ReportSubject.Rating => $"Written by {who}: {reported.Title}",
            _ => $"Conversation with {who}: {reported.Title}"
        };
    }

    public static string Describe(CaseOutcome outcome) => outcome switch
    {
        CaseOutcome.Dismissed => "Dismissed",
        CaseOutcome.ListingRemoved => "Listing removed",
        CaseOutcome.RatingRemoved => "Rating removed",
        CaseOutcome.Warned => "Member warned",
        _ => "Passed to an administrator"
    };
}
