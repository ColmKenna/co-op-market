namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    /// <summary>The member's open and accepted requests, whether they made or received them, newest first.</summary>
    /// <param name="listingId">Only for this listing, or null for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public Task<ApiResult<RequestSummaryDto[]>> GetRequestsAsync(Guid? listingId, CancellationToken cancellationToken) =>
        SendAsync<RequestSummaryDto[]>(
            token => httpClient.GetAsync("/api/v1/requests" + (listingId is null ? "" : $"?listingId={listingId}"), token),
            cancellationToken);

    public Task<ApiResult<RequestDto>> GetRequestAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<RequestDto>(token => httpClient.GetAsync($"/api/v1/requests/{id}", token), cancellationToken);

    /// <summary>Asks for a listing. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> SendRequestAsync(
        Guid id, Guid listingId, string? purpose, string? timing, int daysOpen, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/requests/{id}", new { listingId, purpose, timing, daysOpen }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> AnswerRequestAsync(Guid id, bool accept, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/requests/{id}/answer", new { accept }, token), Nothing,
            cancellationToken);

    /// <summary>Keeps a request open for another week.</summary>
    public Task<ApiResult<Done>> ExtendRequestAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/requests/{id}/extension", content: null, token), Nothing, cancellationToken);

    /// <summary>What the two members of an accepted request said and agreed.</summary>
    public Task<ApiResult<ExchangeDto>> GetExchangeAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync<ExchangeDto>(token => httpClient.GetAsync($"/api/v1/exchanges/{requestId}", token), cancellationToken);

    /// <summary>Sends a message. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> SendMessageAsync(
        Guid requestId, Guid messageId, string? text, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/messages/{messageId}", new { text }, token),
            Nothing, cancellationToken);

    /// <summary>Proposes terms, in place of any that wait for an answer. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ProposeTermsAsync(
        Guid requestId, Guid messageId, string? inReturn, string? returnBy, string? amount, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/exchanges/{requestId}/proposals/{messageId}", new { inReturn, returnBy, amount }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> AcceptTermsAsync(Guid requestId, Guid proposalId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync(
                $"/api/v1/exchanges/{requestId}/proposals/{proposalId}/acceptance", content: null, token),
            Nothing, cancellationToken);

    /// <summary>Opens a page to pay what the member agreed to, or the one that is open already. Safe to repeat.</summary>
    /// <param name="requestId">The request that led to the exchange.</param>
    /// <param name="termsId">The agreed terms that the member saw.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public Task<ApiResult<SharingCheckoutDto>> StartPaymentAsync(Guid requestId, Guid termsId, CancellationToken cancellationToken) =>
        SendAsync<SharingCheckoutDto>(
            token => httpClient.PostAsJsonAsync($"/api/v1/exchanges/{requestId}/payment", new { termsId }, token), cancellationToken);

    /// <summary>Records the payment if it is complete. Safe to repeat.</summary>
    public Task<ApiResult<Done>> CheckPaymentAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/exchanges/{requestId}/payment/check", content: null, token), Nothing,
            cancellationToken);

    /// <summary>Closes the payment page, so that nothing can be paid there any more. Safe to repeat.</summary>
    public Task<ApiResult<Done>> StopPaymentAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/exchanges/{requestId}/payment/expire", content: null, token), Nothing,
            cancellationToken);

    /// <summary>How the member gets the money that others pay them.</summary>
    public Task<ApiResult<PayoutsDto>> GetPayoutsAsync(CancellationToken cancellationToken) =>
        SendAsync<PayoutsDto>(token => httpClient.GetAsync("/api/v1/payouts", token), cancellationToken);

    /// <summary>Makes a link to Stripe, where the member sets up payouts or changes their details.</summary>
    public Task<ApiResult<PayoutLinkDto>> StartPayoutsAsync(CancellationToken cancellationToken) =>
        SendAsync<PayoutLinkDto>(token => httpClient.PostAsync("/api/v1/payouts/link", content: null, token), cancellationToken);

    /// <summary>Records what the member changed at Stripe. Safe to repeat.</summary>
    public Task<ApiResult<Done>> CheckPayoutsAsync(CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PostAsync("/api/v1/payouts/check", content: null, token), Nothing, cancellationToken);

    /// <summary>Ends an exchange before anything changes hands.</summary>
    public Task<ApiResult<Done>> CloseExchangeAsync(Guid requestId, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/exchanges/{requestId}/closing", new { reason }, token), Nothing,
            cancellationToken);

    /// <summary>Says that it changed hands, under the agreed terms that the member saw. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ConfirmHandoverAsync(Guid requestId, Guid termsId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/handover", new { termsId }, token), Nothing,
            cancellationToken);

    /// <summary>Takes that back, until the other member has confirmed as well.</summary>
    public Task<ApiResult<Done>> TakeBackHandoverAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/exchanges/{requestId}/handover", token), Nothing, cancellationToken);

    /// <summary>Confirms that a lent item is back. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ConfirmReturnAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/exchanges/{requestId}/return", content: null, token), Nothing, cancellationToken);

    /// <summary>Gives the borrower more time. Safe to repeat.</summary>
    public Task<ApiResult<Done>> ExtendLoanAsync(Guid requestId, string? dueOn, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/due-date", new { dueOn }, token), Nothing,
            cancellationToken);

    /// <summary>Suggests how to hand something over. Safe to repeat with the same plan ID.</summary>
    public Task<ApiResult<Done>> PlanHandoverAsync(
        Guid requestId, Guid planId, HandoverMethod? method, string? day, string? time, string? place,
        CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/exchanges/{requestId}/handover-plans/{planId}", new { method = method?.ToString(), day, time, place }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> AcceptHandoverPlanAsync(Guid requestId, Guid planId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/exchanges/{requestId}/handover-plans/{planId}/acceptance", content: null, token),
            Nothing, cancellationToken);

    /// <summary>Asks the owner of a borrowed item for more time.</summary>
    public Task<ApiResult<Done>> AskForMoreTimeAsync(Guid requestId, string? dueOn, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/more-time", new { dueOn }, token), Nothing,
            cancellationToken);

    /// <param name="requestId">The request that led to the loan.</param>
    /// <param name="dueOn">What the owner saw that the borrower asks for.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public Task<ApiResult<Done>> DeclineMoreTimeAsync(Guid requestId, string? dueOn, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/exchanges/{requestId}/more-time/refusal", new { dueOn }, token), Nothing,
            cancellationToken);

    /// <summary>Closes a loan, because the item isn't coming back.</summary>
    public Task<ApiResult<Done>> GiveUpLoanAsync(Guid requestId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/exchanges/{requestId}/giving-up", content: null, token), Nothing,
            cancellationToken);

    /// <summary>Publishes or changes the member's review of the other one. Safe to repeat.</summary>
    public Task<ApiResult<Done>> SaveReviewAsync(
        Guid requestId, int? rating, string? comment, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/exchanges/{requestId}/review", new { rating, comment }, token), Nothing,
            cancellationToken);

    /// <summary>What other members wrote about someone.</summary>
    public Task<ApiResult<ReviewsDto>> GetReviewsAsync(Guid memberId, int page, CancellationToken cancellationToken) =>
        SendAsync<ReviewsDto>(
            token => httpClient.GetAsync($"/api/v1/members/{memberId}/reviews?page={page}", token), cancellationToken);

    /// <summary>Everything the member has borrowed, soonest due first.</summary>
    public Task<ApiResult<LoanDto[]>> GetLoansAsync(CancellationToken cancellationToken) =>
        SendAsync<LoanDto[]>(token => httpClient.GetAsync("/api/v1/loans", token), cancellationToken);
}
