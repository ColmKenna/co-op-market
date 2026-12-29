namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<ClaimDto>> GetClaimAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ClaimDto>(token => httpClient.GetAsync($"/api/v1/claims/{id}", token), cancellationToken);

    /// <returns>A JPEG file.</returns>
    public Task<StreamedResponse> GetClaimPhotoAsync(Guid claimId, Guid photoId, CancellationToken cancellationToken) =>
        StreamImageAsync($"/api/v1/claims/{claimId}/photos/{photoId}", null, cancellationToken);

    /// <summary>Says that a lent item came back damaged or not at all. Safe to repeat with the same ID.</summary>
    /// <param name="id">The new claim.</param>
    /// <param name="requestId">The request that led to the loan.</param>
    /// <param name="kind">What happened.</param>
    /// <param name="text">The owner's account of it.</param>
    /// <param name="wanted">What would put it right.</param>
    /// <param name="photos">Photos of it, if any.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public Task<ApiResult<Done>> RaiseClaimAsync(
        Guid id, Guid requestId, ClaimKind? kind, string? text, string? wanted, IReadOnlyList<IFormFile> photos,
        CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(kind?.ToString() ?? ""), "kind");
                form.Add(new StringContent(text ?? ""), "text");
                form.Add(new StringContent(wanted ?? ""), "wanted");
                AddPhotos(form, photos, token);
                return await httpClient.PutAsync($"/api/v1/exchanges/{requestId}/claims/{id}", form, token);
            },
            Nothing, cancellationToken);

    /// <summary>Changes what the owner of the item asks for.</summary>
    public Task<ApiResult<Done>> ChangeClaimAsync(Guid id, string? wanted, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/claims/{id}/wanted", new { wanted }, token), Nothing, cancellationToken);

    /// <summary>Accepts what the owner of the item asks for.</summary>
    public Task<ApiResult<Done>> AcceptClaimAsync(Guid id, Guid wantedId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/claims/{id}/acceptance", new { wantedId }, token), Nothing,
            cancellationToken);

    /// <summary>Disagrees with a claim, and says why. Safe to repeat with the same statement ID.</summary>
    public Task<ApiResult<Done>> DisputeClaimAsync(
        Guid id, Guid statementId, string? text, IReadOnlyList<IFormFile> photos, CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(text ?? ""), "text");
                AddPhotos(form, photos, token);
                return await httpClient.PutAsync($"/api/v1/claims/{id}/statements/{statementId}", form, token);
            },
            Nothing, cancellationToken);

    /// <summary>Answers a moderator's question about a claim. Safe to repeat.</summary>
    public Task<ApiResult<Done>> AnswerClaimQuestionAsync(
        Guid id, Guid questionId, string? answer, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/claims/{id}/answers/{questionId}", new { answer }, token), Nothing,
            cancellationToken);

    public Task<ApiResult<ClaimQueueDto>> GetClaimCasesAsync(bool closed, int page, CancellationToken cancellationToken) =>
        SendAsync<ClaimQueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/claims?closed={(closed ? "true" : "false")}&page={page}", token),
            cancellationToken);

    public Task<ApiResult<ClaimCaseDto>> GetClaimCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ClaimCaseDto>(token => httpClient.GetAsync($"/api/v1/moderation/claims/{id}", token), cancellationToken);

    /// <returns>A JPEG file, for a moderator.</returns>
    public Task<StreamedResponse> GetClaimCasePhotoAsync(Guid claimId, Guid photoId, CancellationToken cancellationToken) =>
        StreamImageAsync($"/api/v1/moderation/claims/{claimId}/photos/{photoId}", null, cancellationToken);

    /// <summary>Reads what the two members of a claim wrote to each other. The API records each call for good.</summary>
    public Task<ApiResult<ReadMessageDto[]>> OpenClaimConversationAsync(Guid claimId, CancellationToken cancellationToken) =>
        SendAsync<ReadMessageDto[]>(
            token => httpClient.PostAsync($"/api/v1/moderation/claims/{claimId}/conversation", null, token), cancellationToken);

    /// <summary>Asks a member of a claim something. Safe to repeat with the same question ID.</summary>
    public Task<ApiResult<Done>> AskAboutClaimAsync(
        Guid id, Guid questionId, ClaimParty? of, string? text, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/moderation/claims/{id}/questions/{questionId}", new { of = of?.ToString(), text }, token),
            Nothing, cancellationToken);

    /// <param name="refund">How much the borrower gets back, in euro, or nothing.</param>
    /// <param name="steps">What <see cref="ClaimCaseDto.Steps" /> was when the moderator looked.</param>
    public Task<ApiResult<Done>> DecideClaimAsync(
        Guid id, ClaimDecision? decision, string? reason, string? refund, int steps, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync(
                $"/api/v1/moderation/claims/{id}/decision", new { decision = decision?.ToString(), reason, refund, steps }, token),
            Nothing, cancellationToken);

    /// <returns>The refunds that failed and that nobody dealt with, oldest first.</returns>
    public Task<ApiResult<FailedRefundsDto>> GetFailedRefundsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<FailedRefundsDto>(token => httpClient.GetAsync($"/api/v1/moderation/refunds?page={page}", token), cancellationToken);

    /// <summary>Asks Stripe again for a refund that failed.</summary>
    public Task<ApiResult<Done>> RetryRefundAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/moderation/refunds/{id}/retry", content: null, token), Nothing, cancellationToken);

    /// <summary>Says that a failed refund was dealt with another way.</summary>
    public Task<ApiResult<Done>> SettleRefundAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/moderation/refunds/{id}/settlement", content: null, token), Nothing,
            cancellationToken);

    public Task<ApiResult<Done>> WithdrawClaimAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PostAsync($"/api/v1/claims/{id}/withdrawal", content: null, token), Nothing, cancellationToken);
}
