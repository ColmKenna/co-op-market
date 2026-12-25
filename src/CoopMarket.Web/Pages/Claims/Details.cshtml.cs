using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Claims;

/// <summary>One claim, for the owner who raised it and the borrower who answers. A suspended member can still settle it.</summary>
[Authorize]
[RequestSizeLimit(NewModel.MaxRequestBytes)]
public sealed class DetailsModel(CoopMarketApiClient apiClient) : PageModel
{
    public ClaimDto? Current { get; private set; }
    public bool ApiFailed { get; private set; }

    /// <summary>Whether something else happened to the claim before the member's click.</summary>
    public bool WasTooLate { get; private set; }

    /// <summary>Made with the form, so that sending it twice sends one statement.</summary>
    [BindProperty] public Guid StatementId { get; set; }

    // What the member typed. Kept when something needs correcting.
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public string? Wanted { get; set; }
    [BindProperty] public string? Answer { get; set; }
    [BindProperty] public List<IFormFile> Photos { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (StatementId == Guid.Empty)
            StatementId = Guid.NewGuid();
        ApiResult<ClaimDto> result = await apiClient.GetClaimAsync(id, cancellationToken);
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

    public async Task<IActionResult> OnPostAcceptAsync(Guid id, Guid wantedId, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AcceptClaimAsync(id, wantedId, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostDisputeAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.DisputeClaimAsync(id, StatementId, Text, Photos, cancellationToken), cancellationToken);

    /// <summary>Answers a moderator's question.</summary>
    public async Task<IActionResult> OnPostAnswerAsync(Guid id, Guid questionId, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AnswerClaimQuestionAsync(id, questionId, Answer, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostChangeAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.ChangeClaimAsync(id, Wanted, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.WithdrawClaimAsync(id, cancellationToken), cancellationToken);

    private async Task<IActionResult> FinishAsync(Guid id, ApiResult<Done> result, CancellationToken cancellationToken)
    {
        if (result.Value is not null)
            return RedirectToPage(new { id });
        // The API has recorded the refusal.
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        // The API says what is missing.
        ModelState.Clear();
        IActionResult page = await OnGetAsync(id, cancellationToken);
        WasTooLate = result.Status == HttpStatusCode.Conflict;
        ApiFailed |= !ModelState.AddErrors(result) && result.Status is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound);
        return page;
    }
}
