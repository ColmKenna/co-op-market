using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Moderation;

/// <summary>Everything reported about the same thing, and the moderator's decision.</summary>
[Authorize]
public sealed class CaseModel(CoopMarketApiClient apiClient) : PageModel
{
    public CaseDto? Current { get; private set; }

    /// <summary>The reported conversation, once the moderator opened it.</summary>
    public IReadOnlyList<ReadMessageDto>? Messages { get; private set; }

    public bool ApiFailed { get; private set; }

    /// <summary>Whether someone reported it again or decided on it before the moderator's click.</summary>
    public bool HasChanged { get; private set; }

    [BindProperty] public CaseOutcome? Outcome { get; set; }
    [BindProperty] public string? Note { get; set; }

    public static readonly IReadOnlyList<(Severity Severity, string Name)> Severities =
    [
        (Severity.Urgent, "Urgent"), (Severity.High, "High"), (Severity.Normal, "Normal"), (Severity.Low, "Low")
    ];

    /// <summary>What the moderator can do about the case.</summary>
    public IEnumerable<(CaseOutcome Outcome, string Name)> Outcomes =>
    [
        .. Current?.Case.SubjectType == ReportSubject.Listing ? [(CaseOutcome.ListingRemoved, "Remove the listing for good")] : Array.Empty<(CaseOutcome, string)>(),
        (CaseOutcome.Warned, "Warn the member"),
        (CaseOutcome.Escalated, "Ask an administrator to suspend the member"),
        (CaseOutcome.Dismissed, "Dismiss, because nothing is wrong or it was reported before")
    ];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<CaseDto> result = await apiClient.GetCaseAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Current = result.Value;
        if (Current is null)
        {
            ApiFailed = result.Status != HttpStatusCode.NotFound;
            Response.StatusCode = ApiFailed ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostRankAsync(Guid id, Severity? severity, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.RankCaseAsync(id, severity, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostCloseAsync(Guid id, int reportCount, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.CloseCaseAsync(id, Outcome, Note, reportCount, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostConversationAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<ReadMessageDto[]> result = await apiClient.OpenConversationAsync(id, cancellationToken);
        Messages = result.Value;
        return await ShowAsync(id, result, cancellationToken);
    }

    private async Task<IActionResult> FinishAsync(Guid id, ApiResult<Done> result, CancellationToken cancellationToken) =>
        result.Value is not null ? RedirectToPage(new { id }) : await ShowAsync(id, result, cancellationToken);

    private async Task<IActionResult> ShowAsync<T>(Guid id, ApiResult<T> result, CancellationToken cancellationToken)
        where T : class
    {
        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        ModelState.Clear();
        IActionResult page = await OnGetAsync(id, cancellationToken);
        HasChanged = result.Status == HttpStatusCode.Conflict;
        ApiFailed |= result.Value is null && !ModelState.AddErrors(result) &&
                     result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return page;
    }
}
