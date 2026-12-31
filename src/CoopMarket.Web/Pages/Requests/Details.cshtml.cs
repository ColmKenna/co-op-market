using System.Globalization;
using System.Net;
using CoopMarket.Web.Pages.Shared;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CoopMarket.Web.Pages.Requests;

/// <summary>One request, for the member who made it and the one who answers it.</summary>
[Authorize]
public sealed class DetailsModel(CoopMarketApiClient apiClient, MemberStanding standing, TimeProvider clock) : PageModel
{
    private readonly DateOnly _today = IrishTime.Today(clock);

    public RequestDto? Current { get; private set; }
    public bool ApiFailed { get; private set; }
    public bool AskForLocation { get; private set; }

    /// <summary>What the members arrange, once the request is accepted.</summary>
    public ExchangeDto? Exchange { get; private set; }

    /// <summary>The earliest return date a member can propose, in HTML date format.</summary>
    public string ReturnByMin => IrishTime.ToHtmlDate(IrishTime.WithinOneYearRange(_today).Min);

    /// <summary>Whether the owner can still say yes to the later due date that the borrower asks for.</summary>
    public bool CanGiveAskedTime => Exchange?.AskedDueOn >= _today;

    /// <summary>The earliest new due date for a loan, in HTML date format.</summary>
    public string DueOnMin => IrishTime.ToHtmlDate(IrishTime.LaterDueDateRange(_today, Exchange?.DueOn).Min);

    /// <summary>The latest return date a member can propose, in HTML date format.</summary>
    public string ReturnByMax => IrishTime.ToHtmlDate(IrishTime.WithinOneYearRange(_today).Max);

    /// <summary>The proposed return date field with Irish calendar bounds and instructions.</summary>
    public DateRangeField ReturnByField => DateRangeField.WithinOneYear(
        id: "returnBy",
        name: "returnBy",
        label: "Back by",
        validationKey: nameof(ReturnBy),
        value: ReturnBy,
        today: _today);

    /// <summary>The handover day field with Irish calendar bounds and instructions.</summary>
    public DateRangeField DayField => DateRangeField.WithinOneYear(
        id: "day",
        name: "day",
        label: "Day",
        validationKey: nameof(Day),
        value: Day,
        today: _today);

    /// <summary>Builds the loan extension date field with its dynamic Irish calendar lower bound.</summary>
    public DateRangeField DueOnField(string label, string? contextHint = null) => DateRangeField.LaterDueDate(
        id: "dueOn",
        name: "dueOn",
        label: label,
        validationKey: nameof(DueOn),
        value: DueOn,
        today: _today,
        currentDueOn: Exchange?.DueOn,
        contextHint: contextHint);

    /// <summary>Whether the member is suspended, and so can only see to a loan.</summary>
    public bool IsSuspended { get; private set; }

    /// <summary>Whether to offer the form for messages.</summary>
    public bool CanTalk => Exchange?.OpenClaim is not null ||
                           (Exchange is { IsOpen: true } && (!IsSuspended || Exchange.Status == ExchangeStatus.OnLoan));

    /// <summary>Whether to offer the forms for terms and for ending the exchange.</summary>
    public bool CanChange => !IsSuspended && Exchange is { IsBeforeHandover: true };

    /// <summary>Whether the agreed return date has passed, so that nothing can be paid or change hands until there is a new one.</summary>
    public bool HasReturnDatePassed => Exchange?.Agreed?.ReturnBy < _today;

    /// <summary>Whether to offer the member who asked to pay the agreed money.</summary>
    public bool CanPay => CanChange && !HasReturnDatePassed && Current is { IsYours: true } &&
                          Exchange is { AwaitsPayment: true, PaymentsEnabled: true };

    /// <summary>Made with each form, so that sending it twice sends one message.</summary>
    public Guid NextMessageId { get; } = Guid.NewGuid();

    // What the member typed. Kept when something needs correcting.
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public string? InReturn { get; set; }
    [BindProperty] public string? ReturnBy { get; set; }
    [BindProperty] public string? Amount { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? DueOn { get; set; }
    [BindProperty] public bool ConfirmExtension { get; set; }
    [BindProperty] public HandoverMethod? Method { get; set; }
    [BindProperty] public string? Day { get; set; }
    [BindProperty] public string? Time { get; set; }
    [BindProperty] public string? Place { get; set; }
    [BindProperty] public int? Rating { get; set; }
    [BindProperty] public string? Comment { get; set; }

    /// <summary>The ratings a member can give, best first.</summary>
    public static readonly IReadOnlyList<(int Rating, string Name)> Ratings =
        [(5, "5, excellent"), (4, "4, good"), (3, "3, all right"), (2, "2, poor"), (1, "1, bad")];

    /// <summary>Whether the terms are still there but can't be accepted.</summary>
    public bool CannotAgree { get; private set; }

    /// <summary>Whether the payment service didn't answer, so that it isn't known whether anything was paid.</summary>
    public bool PaymentFailed { get; private set; }

    /// <summary>Whether something else happened to the request before the member's click.</summary>
    public bool WasTooLate { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        ApiResult<RequestDto> result = await apiClient.GetRequestAsync(id, cancellationToken);
        if (result.Status == HttpStatusCode.Forbidden)
            return RedirectToPage("/Account/AccessDenied");

        Current = result.Value;
        if (Current is null)
        {
            ApiFailed = this.SetMissingStatus(result.Status);
            return Page();
        }

        await LoadAcceptedExchangeAsync(id, Current, cancellationToken);
        return Page();
    }

    private async Task LoadAcceptedExchangeAsync(Guid id, RequestDto current, CancellationToken cancellationToken)
    {
        Task<SuspensionNoticeDto?> suspensionTask = standing.FindSuspensionAsync(HttpContext);
        Task<ApiResult<ExchangeDto>>? exchangeTask = current.Status == RequestStatus.Accepted
            ? apiClient.GetExchangeAsync(id, cancellationToken)
            : null;
        Task<bool> askForLocationTask = apiClient.ShouldAskForLocationAsync(current.DistanceKm, cancellationToken);

        await Task.WhenAll(
            suspensionTask,
            exchangeTask ?? Task.CompletedTask,
            askForLocationTask);

        IsSuspended = await suspensionTask is not null;
        AskForLocation = await askForLocationTask;
        if (exchangeTask is null)
            return;

        Exchange = (await exchangeTask).Value;
        ApiFailed = Exchange is null;
        if (Exchange is not null)
            HydrateExchangeForm(Exchange);
    }

    private void HydrateExchangeForm(ExchangeDto exchange)
    {
        TermsDto? terms = exchange.Proposed ?? exchange.Agreed;
        InReturn ??= terms?.InReturn;
        ReturnBy ??= terms?.ReturnBy?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Once paid, only the same amount can be proposed. Until then, an amount that the member cleared stays blank.
        if (exchange is { IsPaid: true, Payment: { } payment })
            Amount = Euro.ToInput(payment.GrossCents);
        else if (!ModelState.ContainsKey(nameof(Amount)) && terms?.AmountCents is { } cents)
            Amount = Euro.ToInput(cents);

        HandoverPlanDto? plan = exchange.HandoverPlan;
        Method ??= plan?.Method;
        Day ??= plan?.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Time ??= plan?.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        Place ??= plan?.Place;

        Rating ??= exchange.YourReview?.Rating;
        Comment ??= exchange.YourReview?.Comment;
    }

    public async Task<IActionResult> OnPostAnswerAsync(Guid id, bool accept, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AnswerRequestAsync(id, accept, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostExtendAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.ExtendRequestAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostMessageAsync(Guid id, Guid messageId, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.SendMessageAsync(id, messageId, Text, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostProposeAsync(Guid id, Guid messageId, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.ProposeTermsAsync(id, messageId, InReturn, ReturnBy, Amount, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostAgreeAsync(Guid id, Guid proposalId, CancellationToken cancellationToken)
    {
        IActionResult page = await FinishAsync(
            id, await apiClient.AcceptTermsAsync(id, proposalId, cancellationToken), cancellationToken);
        CannotAgree = WasTooLate && Exchange?.Proposed?.Id == proposalId;
        WasTooLate &= !CannotAgree;
        return page;
    }

    public async Task<IActionResult> OnPostPayAsync(Guid id, Guid termsId, CancellationToken cancellationToken)
    {
        ApiResult<SharingCheckoutDto> result = await apiClient.StartPaymentAsync(id, termsId, cancellationToken);
        return result.Value?.Url is { } url
            ? Redirect(url)
            : await FinishPaymentAsync(id, result, cancellationToken);
    }

    /// <summary>Where the payment service sends the member once they have paid.</summary>
    public async Task<IActionResult> OnGetPaymentAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishPaymentAsync(id, await apiClient.CheckPaymentAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostStopPaymentAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishPaymentAsync(id, await apiClient.StopPaymentAsync(id, cancellationToken), cancellationToken);

    private async Task<IActionResult> FinishPaymentAsync<T>(Guid id, ApiResult<T> result, CancellationToken cancellationToken)
        where T : class
    {
        IActionResult page = await FinishAsync(id, result, cancellationToken);
        // The exchange could be read again, so only the payment service is down.
        PaymentFailed = ApiFailed && Exchange is not null;
        ApiFailed &= !PaymentFailed;
        return page;
    }

    public async Task<IActionResult> OnPostPlanAsync(Guid id, Guid planId, CancellationToken cancellationToken) =>
        await FinishAsync(
            id, await apiClient.PlanHandoverAsync(id, planId, Method, Day, Time, Place, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostAcceptPlanAsync(Guid id, Guid planId, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AcceptHandoverPlanAsync(id, planId, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostCloseAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.CloseExchangeAsync(id, Reason, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostConfirmAsync(Guid id, Guid termsId, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.ConfirmHandoverAsync(id, termsId, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostTakeBackAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.TakeBackHandoverAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostReturnAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.ConfirmReturnAsync(id, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostExtendLoanAsync(Guid id, CancellationToken cancellationToken)
    {
        // Enter in the date field sends the form without opening the confirmation.
        if (!ConfirmExtension)
        {
            ModelState.AddModelError(nameof(ConfirmExtension), "Confirm that you understand you cannot choose an earlier day afterwards.");
            return await OnGetAsync(id, cancellationToken);
        }
        return await FinishAsync(id, await apiClient.ExtendLoanAsync(id, DueOn, cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostAskForTimeAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.AskForMoreTimeAsync(id, DueOn, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostDeclineTimeAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.DeclineMoreTimeAsync(id, DueOn, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostReviewAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.SaveReviewAsync(id, Rating, Comment, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostGiveUpAsync(Guid id, CancellationToken cancellationToken) =>
        await FinishAsync(id, await apiClient.GiveUpLoanAsync(id, cancellationToken), cancellationToken);

    private Task<IActionResult> FinishAsync<T>(Guid id, ApiResult<T> result, CancellationToken cancellationToken) where T : class =>
        this.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => RedirectToPage(new { id }),
                ReloadAsync = () => OnGetAsync(id, cancellationToken),
                OnFailure = (isConflict, apiFailed) =>
                {
                    WasTooLate = isConflict;
                    ApiFailed |= apiFailed;
                }
            });
}
