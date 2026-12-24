using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Reports;

/// <summary>How a report stands, for whoever sent it, or what a moderator decided, for the member it is about.</summary>
[Authorize]
public sealed class DetailsModel(CoopMarketApiClient apiClient) : PageModel
{
    public OwnCaseDto? Case { get; private set; }
    public bool ApiFailed { get; private set; }

    public string Heading => Case switch
    {
        null => ApiFailed ? "Report unavailable" : "Report not found",
        { IsAboutYou: false } => $"Your report about {What}",
        { Progress: ReportProgress.ListingRemoved } removed => $"We removed your listing: {removed.Title}",
        _ => "You received a formal warning"
    };

    private string What => Case is { Title.Length: > 0 } titled ? titled.Title : Case?.MemberName ?? "a former member";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<OwnCaseDto> result = await apiClient.GetOwnCaseAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Case = result.Value;
        if (Case is null)
        {
            ApiFailed = result.Status != HttpStatusCode.NotFound;
            Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
        }

        return Page();
    }
}
