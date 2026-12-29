using System.Net;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Moderation;

/// <summary>One claim, for a moderator who reads both sides, asks questions and decides.</summary>
[Authorize]
public sealed class ClaimModel(CoopMarketApiClient apiClient, TimeProvider clock) : PageModel
{
    public ClaimCaseDto? Current { get; private set; }

    /// <summary>What the two members wrote to each other, once the moderator opened it.</summary>
    public IReadOnlyList<ReadMessageDto>? Messages { get; private set; }

    public bool ApiFailed { get; private set; }

    /// <summary>Whether something happened to the claim before the moderator's click.</summary>
    public bool HasChanged { get; private set; }

    /// <summary>Made with the form, so that sending it twice asks one question.</summary>
    [BindProperty] public Guid QuestionId { get; set; }

    [BindProperty] public ClaimParty? Of { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public ClaimDecision? Decision { get; set; }
    [BindProperty] public string? Reason { get; set; }

    /// <summary>How much the borrower gets back, in euro.</summary>
    [BindProperty] public string? Refund { get; set; }

    public string Status => ClaimsModel.Describe(Current!.Claim, clock);

    public bool CanDecide => ClaimsModel.CanDecide(Current!.Claim, clock);

    /// <summary>Who can be asked something now. Nobody who left, or who still owes an answer.</summary>
    public IReadOnlyList<ClaimParty> Askable =>
    [
        .. Enum.GetValues<ClaimParty>().Where(party =>
            Current!.AskableAtUtc <= clock.GetUtcNow() &&
            (party == ClaimParty.Owner ? Current.Claim.OwnerName : Current.Claim.BorrowerName) is not null &&
            !Current.Questions.Any(question => question.Of == party && question.Answer is null))
    ];

    public IReadOnlyList<(string What, DateTimeOffset At, string Account)> History =>
    [
        .. Current!.Readings.Select(reading => ("Conversation read", reading.AtUtc, reading.AccountId))
            .Concat(Current.Questions.Select(question =>
                ($"Question for {Current.Claim.Name(question.Of)}", question.AskedAtUtc, question.AskedBy)))
            .Concat(Current is { DecidedBy: { } account, Claim.ClosedAtUtc: { } decided } ? [("Decided", decided, account)] : [])
            .OrderBy(step => step.Item2)
    ];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (QuestionId == Guid.Empty)
            QuestionId = Guid.NewGuid();
        ApiResult<ClaimCaseDto> result = await apiClient.GetClaimCaseAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Current = result.Value;
        if (Current is null)
            ApiFailed = this.SetMissingStatus(result.Status);

        return Page();
    }

    public async Task<IActionResult> OnPostConversationAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<ReadMessageDto[]> result = await apiClient.OpenClaimConversationAsync(id, cancellationToken);
        if (result.Value is null)
            return await FinishAsync(id, result, cancellationToken);

        Messages = result.Value;
        ModelState.Clear();
        return await OnGetAsync(id, cancellationToken);
    }

    public async Task<IActionResult> OnPostAskAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AskAboutClaimAsync(id, QuestionId, Of, Text, cancellationToken), cancellationToken);

    /// <param name="id">The claim.</param>
    /// <param name="steps">How much had happened when the moderator looked.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public async Task<IActionResult> OnPostDecideAsync(Guid id, int steps, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.DecideClaimAsync(id, Decision, Reason, Refund, steps, cancellationToken), cancellationToken);

    private Task<IActionResult> FinishAsync<T>(Guid id, ApiResult<T> result, CancellationToken cancellationToken)
        where T : class =>
        this.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => RedirectToPage(new { id }),
                ReloadAsync = () => OnGetAsync(id, cancellationToken),
                OnFailure = (isConflict, apiFailed) =>
                {
                    HasChanged = isConflict;
                    ApiFailed |= apiFailed;
                },
                ClearModelState = true
            });
}
