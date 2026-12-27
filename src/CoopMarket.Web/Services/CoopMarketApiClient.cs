using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Polly;

namespace CoopMarket.Web.Services;

/// <summary>A file that the API is still sending. Dispose after streaming completes.</summary>
public sealed class StreamedResponse : IDisposable
{
    private readonly HttpResponseMessage? _response;

    public StreamedResponse(HttpStatusCode? status, HttpResponseMessage? response = null, Stream? content = null)
    {
        Status = status;
        _response = response;
        Content = content;
    }

    public HttpStatusCode? Status { get; }
    public Stream? Content { get; }
    public string? ContentType => _response?.Content.Headers.ContentType?.ToString();
    public string? FileName => _response?.Content.Headers.ContentDisposition?.FileName?.Trim('"');
    public string? ETag => _response?.Headers.ETag?.ToString();
    public string? CacheControl => _response?.Headers.CacheControl?.ToString();

    public void Dispose()
    {
        Content?.Dispose();
        _response?.Dispose();
    }
}

/// <summary>Calls <c>CoopMarket.Api</c> as the signed-in user, or as nobody for a visitor.</summary>
public sealed class CoopMarketApiClient(HttpClient httpClient, PlacesCache? placesCache = null)
{
    /// <summary>Creates the signed-in member's profile the first time, and returns it unchanged after that.</summary>
    public Task<ApiResult<MemberDto>> EnsureOwnProfileAsync(string displayName, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me", new { displayName }, token), cancellationToken);

    /// <summary>
    ///     Starts deleting the signed-in member's account for good. The answer is 401 when they signed in too long ago, 409
    ///     when something isn't finished with another member, and 403 for the staff. Safe to repeat.
    /// </summary>
    public Task<ApiResult<Done>> DeleteAccountAsync(CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync("/api/v1/members/me", token), Nothing, cancellationToken);

    /// <summary>
    ///     Streams a copy of the signed-in member's data, as a ZIP file. The answer is 401 when they signed in too long
    ///     ago, and 409 while another copy is being made for them.
    /// </summary>
    public async Task<StreamedResponse> ExportDataAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/members/me/export");
        return await StreamAsync(request, cancellationToken);
    }

    public Task<ApiResult<MemberDto>> GetMemberAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(token => httpClient.GetAsync($"/api/v1/members/{id}", token), cancellationToken);

    /// <summary>Vouches for a member. The answer is 409 when the signed-in member isn't verified. Safe to repeat.</summary>
    public Task<ApiResult<Done>> VouchAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PutAsync($"/api/v1/members/{id}/vouch", content: null, token), Nothing, cancellationToken);

    /// <summary>Safe to repeat.</summary>
    public Task<ApiResult<Done>> WithdrawVouchAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/members/{id}/vouch", token), Nothing, cancellationToken);

    /// <summary>Everyone the signed-in member blocked.</summary>
    public Task<ApiResult<BlockDto[]>> GetBlocksAsync(CancellationToken cancellationToken) =>
        SendAsync<BlockDto[]>(token => httpClient.GetAsync("/api/v1/members/me/blocks", token), cancellationToken);

    /// <summary>Blocks a member, who isn't told. Safe to repeat.</summary>
    public Task<ApiResult<Done>> BlockAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PutAsync($"/api/v1/members/{id}/block", content: null, token), Nothing, cancellationToken);

    /// <summary>Safe to repeat.</summary>
    public Task<ApiResult<Done>> UnblockAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/members/{id}/block", token), Nothing, cancellationToken);

    public Task<ApiResult<MemberDto>> SetAreaAsync(string? place, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me/area", new { place }, token), cancellationToken);

    public Task<ApiResult<AreaPromptDto>> TakeAreaPromptAsync(CancellationToken cancellationToken) =>
        SendAsync<AreaPromptDto>(
            token => httpClient.PostAsync("/api/v1/members/me/area-prompt", content: null, token), cancellationToken);

    /// <summary>The names of the places people can choose from.</summary>
    public Task<ApiResult<string[]>> GetPlacesAsync(CancellationToken cancellationToken) =>
        placesCache is null
            ? FetchPlacesAsync(cancellationToken)
            : placesCache.GetOrFetchAsync(FetchPlacesAsync, cancellationToken);

    private Task<ApiResult<string[]>> FetchPlacesAsync(CancellationToken cancellationToken) =>
        SendAsync<string[]>(token => httpClient.GetAsync("/api/v1/places", token), cancellationToken);

    public Task<ApiResult<MemberListingsDto>> GetListingsAsync(Guid memberId, int page, CancellationToken cancellationToken) =>
        SendAsync<MemberListingsDto>(
            token => httpClient.GetAsync($"/api/v1/listings?memberId={memberId}&page={page}", token), cancellationToken);

    public Task<ApiResult<NearbyDto>> GetNearbyAsync(
        string place, int radiusKm, ListingKind? kind, bool availableOnly, int page, CancellationToken cancellationToken) =>
        SendAsync<NearbyDto>(
            token => httpClient.GetAsync(
                $"/api/v1/listings/nearby?place={Uri.EscapeDataString(place)}&radiusKm={radiusKm}&page={page}" +
                (kind is null ? "" : $"&kind={kind}") + (availableOnly ? "&availableOnly=true" : ""), token),
            cancellationToken);

    public Task<ApiResult<ListingDto>> GetListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ListingDto>(token => httpClient.GetAsync($"/api/v1/listings/{id}", token), cancellationToken);

    /// <summary>Streams a listing photo from the API without buffering the full image in memory.</summary>
    public async Task<StreamedResponse> GetPhotoAsync(
        Guid listingId, Guid photoId, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/listings/{listingId}/photos/{photoId}");
        if (!string.IsNullOrWhiteSpace(ifNoneMatch))
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await StreamAsync(request, cancellationToken);
    }

    private async Task<StreamedResponse> StreamAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        try
        {
            response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return new StreamedResponse(response.StatusCode, response);

            if (response.IsSuccessStatusCode)
            {
                Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return new StreamedResponse(response.StatusCode, response, stream);
            }

            HttpStatusCode status = response.StatusCode;
            response.Dispose();
            return new StreamedResponse(status);
        }
        catch (Exception error) when (error is HttpRequestException or ExecutionRejectedException)
        {
            response?.Dispose();
            return new StreamedResponse(null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            response?.Dispose();
            return new StreamedResponse(null);
        }
        catch
        {
            response?.Dispose();
            throw;
        }
    }

    /// <summary>Publishes a listing. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> PublishListingAsync(
        Guid id, ListingKind kind, ListingInput input, CancellationToken cancellationToken) =>
        SendFormAsync($"/api/v1/listings/{id}", input, [("kind", kind.ToString())], cancellationToken);

    /// <summary>Replaces what a listing says, and its photos except those to keep.</summary>
    public Task<ApiResult<Done>> EditListingAsync(Guid id, ListingInput input, CancellationToken cancellationToken) =>
        SendFormAsync(
            $"/api/v1/listings/{id}/details", input,
            input.KeepPhotos.Select(photo => ("keepPhotos", photo.ToString())), cancellationToken);

    public Task<ApiResult<Done>> SetAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/listings/{id}/availability", new { isAvailable }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> DeleteListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/listings/{id}", token), Nothing, cancellationToken);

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
        Guid requestId, Guid messageId, string? inReturn, string? returnBy, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/exchanges/{requestId}/proposals/{messageId}", new { inReturn, returnBy }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> AcceptTermsAsync(Guid requestId, Guid proposalId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync(
                $"/api/v1/exchanges/{requestId}/proposals/{proposalId}/acceptance", content: null, token),
            Nothing, cancellationToken);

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

    public Task<ApiResult<ClaimDto>> GetClaimAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ClaimDto>(token => httpClient.GetAsync($"/api/v1/claims/{id}", token), cancellationToken);

    /// <returns>A JPEG file.</returns>
    public Task<ApiResult<byte[]>> GetClaimPhotoAsync(Guid claimId, Guid photoId, CancellationToken cancellationToken) =>
        SendAsync<byte[]>(
            token => httpClient.GetAsync($"/api/v1/claims/{claimId}/photos/{photoId}", token),
            async (content, token) => await content.ReadAsByteArrayAsync(token), cancellationToken);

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
                await AddPhotosAsync(form, photos, token);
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
                await AddPhotosAsync(form, photos, token);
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
    public Task<ApiResult<byte[]>> GetClaimCasePhotoAsync(Guid claimId, Guid photoId, CancellationToken cancellationToken) =>
        SendAsync<byte[]>(
            token => httpClient.GetAsync($"/api/v1/moderation/claims/{claimId}/photos/{photoId}", token),
            async (content, token) => await content.ReadAsByteArrayAsync(token), cancellationToken);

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

    /// <param name="steps">What <see cref="ClaimCaseDto.Steps" /> was when the moderator looked.</param>
    public Task<ApiResult<Done>> DecideClaimAsync(
        Guid id, ClaimDecision? decision, string? reason, int steps, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync(
                $"/api/v1/moderation/claims/{id}/decision", new { decision = decision?.ToString(), reason, steps }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> WithdrawClaimAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PostAsync($"/api/v1/claims/{id}/withdrawal", content: null, token), Nothing, cancellationToken);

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

    public Task<ApiResult<AlertsDto>> GetAlertsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<AlertsDto>(token => httpClient.GetAsync($"/api/v1/alerts?page={page}", token), cancellationToken);

    public Task<ApiResult<UnseenDto>> CountUnseenAlertsAsync(CancellationToken cancellationToken) =>
        SendAsync<UnseenDto>(token => httpClient.GetAsync("/api/v1/alerts/unseen", token), cancellationToken);

    public Task<ApiResult<Done>> MarkAlertsSeenAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync("/api/v1/alerts/seen", new { ids }, token), Nothing, cancellationToken);

    public Task<ApiResult<OwnVerificationDto>> GetOwnVerificationAsync(CancellationToken cancellationToken) =>
        SendAsync<OwnVerificationDto>(
            token => httpClient.GetAsync("/api/v1/members/me/verifications", token), cancellationToken);

    /// <summary>Sends evidence of who the member is or where they live. Safe to repeat with the same ID.</summary>
    /// <param name="fullName">The name on their account, for the administrator to compare.</param>
    public Task<ApiResult<Done>> SendEvidenceAsync(
        Guid id, VerificationKind? kind, string? fullName, IReadOnlyList<IFormFile> photos, CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(kind?.ToString() ?? ""), "kind");
                form.Add(new StringContent(fullName ?? ""), "fullName");
                await AddPhotosAsync(form, photos, token);
                return await httpClient.PutAsync($"/api/v1/members/me/verifications/{id}", form, token);
            },
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> WithdrawEvidenceAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/members/me/verifications/{id}", token), Nothing, cancellationToken);

    public Task<ApiResult<VerificationQueueDto>> GetVerificationsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<VerificationQueueDto>(
            token => httpClient.GetAsync($"/api/v1/verifications?page={page}", token), cancellationToken);

    public Task<ApiResult<VerificationDto>> GetVerificationAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<VerificationDto>(token => httpClient.GetAsync($"/api/v1/verifications/{id}", token), cancellationToken);

    /// <summary>Reads a picture that a member sent as evidence. The API records each call for good.</summary>
    public Task<ApiResult<byte[]>> GetEvidenceAsync(Guid id, Guid pictureId, CancellationToken cancellationToken) =>
        SendAsync<byte[]>(
            token => httpClient.GetAsync($"/api/v1/verifications/{id}/pictures/{pictureId}", token),
            async (content, token) => await content.ReadAsByteArrayAsync(token), cancellationToken);

    public Task<ApiResult<Done>> DecideVerificationAsync(
        Guid id, bool isApproved, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/verifications/{id}/decision", new { isApproved, reason }, token),
            Nothing, cancellationToken);

    /// <summary>The signed-in account, as the API sees it.</summary>
    public Task<ApiResult<AccountDto>> GetAccountAsync(CancellationToken cancellationToken) =>
        SendAsync<AccountDto>(token => httpClient.GetAsync("/api/v1/me", token), cancellationToken);

    /// <summary>Reports something to the moderators. Safe to repeat with the same ID.</summary>
    public Task<ApiResult<ReportReceivedDto>> SendReportAsync(
        Guid id, ReportSubject subjectType, Guid subjectId, ReportReason? reason, string? details,
        CancellationToken cancellationToken) =>
        SendAsync<ReportReceivedDto>(
            token => httpClient.PutAsJsonAsync($"/api/v1/reports/{id}", new
            {
                subjectType = subjectType.ToString(),
                subjectId,
                reason = reason?.ToString(),
                details
            }, token),
            cancellationToken);

    public Task<ApiResult<OwnCaseDto>> GetOwnCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<OwnCaseDto>(token => httpClient.GetAsync($"/api/v1/reports/cases/{id}", token), cancellationToken);

    public Task<ApiResult<QueueDto>> GetCasesAsync(bool closed, int page, CancellationToken cancellationToken) =>
        SendAsync<QueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/cases?closed={(closed ? "true" : "false")}&page={page}", token),
            cancellationToken);

    public Task<ApiResult<CaseDto>> GetCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<CaseDto>(token => httpClient.GetAsync($"/api/v1/moderation/cases/{id}", token), cancellationToken);

    public Task<ApiResult<Done>> RankCaseAsync(Guid id, Severity? severity, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/moderation/cases/{id}/severity", new { severity = severity?.ToString() }, token),
            Nothing, cancellationToken);

    /// <summary>Reads a reported conversation. The API records each call for good.</summary>
    public Task<ApiResult<ReadMessageDto[]>> OpenConversationAsync(Guid caseId, CancellationToken cancellationToken) =>
        SendAsync<ReadMessageDto[]>(
            token => httpClient.PostAsync($"/api/v1/moderation/cases/{caseId}/conversation", null, token), cancellationToken);

    /// <param name="reportCount">How many reports the moderator saw.</param>
    public Task<ApiResult<Done>> CloseCaseAsync(
        Guid id, CaseOutcome? outcome, string? note, int reportCount, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync(
                $"/api/v1/moderation/cases/{id}/closing", new { outcome = outcome?.ToString(), note, reportCount }, token),
            Nothing, cancellationToken);

    /// <summary>What moderators passed on for an administrator to decide, longest waiting first.</summary>
    public Task<ApiResult<QueueDto>> GetEscalationsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<QueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/escalations?page={page}", token), cancellationToken);

    /// <summary>Closes a case that a moderator passed on, without suspending the member.</summary>
    public Task<ApiResult<Done>> DeclineSuspensionAsync(Guid caseId, string? note, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/moderation/cases/{caseId}/review", new { note }, token), Nothing,
            cancellationToken);

    public Task<ApiResult<OwnSuspensionDto>> GetOwnSuspensionAsync(CancellationToken cancellationToken) =>
        SendAsync<OwnSuspensionDto>(token => httpClient.GetAsync("/api/v1/members/me/suspension", token), cancellationToken);

    public Task<ApiResult<RunningSuspensionsDto>> GetSuspensionsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<RunningSuspensionsDto>(
            token => httpClient.GetAsync($"/api/v1/suspensions?page={page}", token), cancellationToken);

    public Task<ApiResult<SuspensionHistoryDto>> GetSuspensionHistoryAsync(Guid memberId, CancellationToken cancellationToken) =>
        SendAsync<SuspensionHistoryDto>(
            token => httpClient.GetAsync($"/api/v1/members/{memberId}/suspensions", token), cancellationToken);

    /// <summary>Suspends a member. Safe to repeat with the same ID.</summary>
    /// <param name="caseId">The report that led to it, or null.</param>
    public Task<ApiResult<Done>> SuspendAsync(
        Guid id, Guid memberId, string? reason, string? privateNote, Guid? caseId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/suspensions/{id}", new { memberId, reason, privateNote, caseId }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> ReinstateAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/suspensions/{id}/ending", content: null, token), Nothing, cancellationToken);

    public Task<ApiResult<CartDto>> GetCartAsync(CancellationToken token) =>
        SendAsync<CartDto>(ct => httpClient.GetAsync("/api/v1/cart", ct), token);

    public Task<ApiResult<CartCountDto>> CountCartAsync(CancellationToken token) =>
        SendAsync<CartCountDto>(ct => httpClient.GetAsync("/api/v1/cart/count", ct), token);

    public Task<ApiResult<Done>> AddToCartAsync(Guid productId, int quantity, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"/api/v1/cart/products/{productId}", new { quantity }, ct), Nothing, token);

    public Task<ApiResult<Done>> SetCartQuantityAsync(Guid productId, int quantity, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/cart/products/{productId}", new { quantity }, ct), Nothing, token);

    public Task<ApiResult<Done>> RemoveFromCartAsync(Guid productId, CancellationToken token) =>
        SendAsync(ct => httpClient.DeleteAsync($"/api/v1/cart/products/{productId}", ct), Nothing, token);

    /// <summary>Takes out what can't be bought, and changes quantities to what can.</summary>
    public Task<ApiResult<Done>> RepairCartAsync(CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync("/api/v1/cart/repair", null, ct), Nothing, token);

    public Task<ApiResult<CheckoutContactDto>> GetCheckoutContactAsync(CancellationToken token) =>
        SendAsync<CheckoutContactDto>(ct => httpClient.GetAsync("/api/v1/checkout/contact", ct), token);

    public Task<ApiResult<CheckoutReviewDto>> ReviewCheckoutAsync(string? county, Guid[] collectFrom, CancellationToken token) =>
        SendAsync<CheckoutReviewDto>(
            ct => httpClient.PostAsJsonAsync("/api/v1/checkout/review", new { county, collectFrom }, ct), token);

    /// <summary>Orders everything in the cart, or nothing. The answer is a conflict when something changed since the review.</summary>
    public Task<ApiResult<Done>> PlaceOrdersAsync(PlaceOrderInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync("/api/v1/checkout", input, ct), Nothing, token);

    public Task<ApiResult<OrderSummaryDto[]>> GetPlacedOrdersAsync(Guid checkoutId, CancellationToken token) =>
        SendAsync<OrderSummaryDto[]>(ct => httpClient.GetAsync($"/api/v1/orders/checkouts/{checkoutId}", ct), token);

    public Task<ApiResult<OrderSummaryDto[]>> GetUnfinishedOrdersAsync(CancellationToken token) =>
        SendAsync<OrderSummaryDto[]>(ct => httpClient.GetAsync("/api/v1/orders/unfinished", ct), token);

    public Task<ApiResult<OrderDto>> GetOrderAsync(Guid id, CancellationToken token) =>
        SendAsync<OrderDto>(ct => httpClient.GetAsync($"/api/v1/orders/{id}", ct), token);

    public Task<ApiResult<CreditDto>> GetCreditAsync(int number, CancellationToken token) =>
        SendAsync<CreditDto>(ct => httpClient.GetAsync($"/api/v1/credit?number={number}", ct), token);

    public Task<ApiResult<Done>> SaveCreditAsync(
        PaymentTerm businessTerm, PaymentTerm privateTerm, decimal? creditLimit, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync("/api/v1/credit", new { businessTerm, privateTerm, creditLimit }, ct), Nothing, token);

    public Task<ApiResult<BuyerDto>> GetBuyerAsync(Guid id, CancellationToken token) =>
        SendAsync<BuyerDto>(ct => httpClient.GetAsync($"/api/v1/credit/buyers/{id}", ct), token);

    public Task<ApiResult<Done>> SaveBuyerAsync(
        Guid id, PaymentTerm? term, LimitChoice limitChoice, decimal? creditLimit, BuyerStatus status, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PutAsJsonAsync(
                $"/api/v1/credit/buyers/{id}", new { term, limitChoice, creditLimit, status }, ct), Nothing, token);

    public Task<ApiResult<RestockDto[]>> RestockRequestsAsync(CancellationToken token) =>
        SendAsync<RestockDto[]>(ct => httpClient.GetAsync("/api/v1/catalogue/me/restock", ct), token);

    public Task<ApiResult<Done>> SetRestockAsync(Guid id, bool subscribe, CancellationToken token)
    {
        string url = $"/api/v1/catalogue/products/{id}/restock";
        return SendAsync(ct => subscribe ? httpClient.PutAsync(url, null, ct) : httpClient.DeleteAsync(url, ct), Nothing, token);
    }

    public Task<ApiResult<ProductDetailsDto>> BrowseProductAsync(Guid id, int? quantity, CancellationToken token) =>
        SendAsync<ProductDetailsDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/products/{id}" +
            (quantity is null ? "" : $"?quantity={quantity}"), ct), token);

    public Task<ApiResult<SellerProfileDto>> BrowseSellerAsync(Guid id, CommerceRole role, CancellationToken token) =>
        SendAsync<SellerProfileDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/sellers/{id}/{role}", ct), token);

    public Task<ApiResult<SearchPageDto>> SearchProductsAsync(QueryString query, CancellationToken token) =>
        SendAsync<SearchPageDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/products{query}", ct), token);

    public Task<ApiResult<byte[]>> CatalogueImageAsync(Guid id, Guid imageId, CancellationToken token) =>
        SendAsync<byte[]>(ct => httpClient.GetAsync($"/api/v1/catalogue/products/{id}/images/{imageId}", ct),
            async (content, ct) => await content.ReadAsByteArrayAsync(ct), token);

    public Task<ApiResult<DeliveryDto>> GetDeliveryAsync(CancellationToken token) =>
        SendAsync<DeliveryDto>(ct => httpClient.GetAsync("/api/v1/catalogue/me/delivery", ct), token);

    public Task<ApiResult<Done>> SaveDeliveryAsync(DeliveryDto input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync("/api/v1/catalogue/me/delivery", input, ct), Nothing, token);

    public Task<ApiResult<InventoryDto>> GetInventoryAsync(Guid id, CancellationToken token) =>
        SendAsync<InventoryDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/me/products/{id}/inventory", ct), token);

    public Task<ApiResult<Done>> SaveInventoryAsync(Guid id, StockInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/products/{id}/inventory", input, ct), Nothing, token);

    public Task<ApiResult<SellerPricingDto>> GetPricesAsync(Guid id, CancellationToken token) =>
        SendAsync<SellerPricingDto>(ct => httpClient.GetAsync($"/api/v1/catalogue/me/products/{id}/prices", ct), token);

    public Task<ApiResult<Done>> SavePricesAsync(Guid id, PriceChangeDto input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/products/{id}/prices", input, ct), Nothing, token);

    public Task<ApiResult<SellerCatalogueDto>> GetProductsAsync(CancellationToken cancellationToken) =>
        SendAsync<SellerCatalogueDto>(
            token => httpClient.GetAsync("/api/v1/catalogue/me/products", token), cancellationToken);

    public Task<ApiResult<ProductCreatedDto>> EditProductAsync(Guid id, DraftInput input, CancellationToken token) =>
        SendAsync<ProductCreatedDto>(ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/products/{id}", input, ct), token);

    public Task<ApiResult<Done>> ChangeProductAsync(Guid id, string version, string action, Guid? imageId,
        bool confirm, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"/api/v1/catalogue/me/products/{id}/actions",
            new { version, action, imageId, confirm }, ct), Nothing, token);

    public Task<ApiResult<byte[]>> ProductImageAsync(Guid id, Guid imageId, CancellationToken token) =>
        SendAsync<byte[]>(ct => httpClient.GetAsync($"/api/v1/catalogue/me/products/{id}/images/{imageId}", ct),
            async (content, ct) => await content.ReadAsByteArrayAsync(ct), token);

    public Task<ApiResult<Done>> UploadProductImagesAsync(Guid id, string version,
        IEnumerable<IFormFile> photos, CancellationToken token) =>
        SendAsync(async ct =>
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(version), "version");
            await AddPhotosAsync(form, photos, ct);
            return await httpClient.PostAsync($"/api/v1/catalogue/me/products/{id}/images", form, ct);
        }, Nothing, token);

    public Task<ApiResult<ProductCreatedDto>> CreateDraftAsync(DraftInput input, CancellationToken cancellationToken) =>
        SendAsync<ProductCreatedDto>(
            token => httpClient.PostAsJsonAsync("/api/v1/catalogue/me/products", input, token), cancellationToken);

    public Task<ApiResult<CommerceProfileDto>> GetCommerceProfileAsync(CancellationToken cancellationToken) =>
        SendAsync<CommerceProfileDto>(token => httpClient.GetAsync("/api/v1/commerce/me", token), cancellationToken);

    public Task<ApiResult<CommerceProfileDto>> SaveCommerceRolesAsync(
        IReadOnlyList<CommerceRole> roles, CommerceRole? defaultRole, CancellationToken cancellationToken) =>
        SendAsync<CommerceProfileDto>(
            token => httpClient.PutAsJsonAsync(
                "/api/v1/commerce/me/roles",
                new { roles = roles.Select(role => role.ToString()).ToArray(), defaultRole = defaultRole?.ToString() },
                token),
            cancellationToken);

    public Task<ApiResult<BusinessProfileDto>> SaveBusinessProfileAsync(
        BusinessProfileInput input, CancellationToken cancellationToken) =>
        SendAsync<BusinessProfileDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/commerce/me/business", input, token),
            cancellationToken);

    public Task<ApiResult<BusinessChangeDto[]>> GetBusinessChangesAsync(CancellationToken cancellationToken) =>
        SendAsync<BusinessChangeDto[]>(
            token => httpClient.GetAsync("/api/v1/commerce/me/business/changes", token), cancellationToken);

    public Task<ApiResult<WholesalerSearchDto>> SearchWholesalersAsync(
        string? query, int page, CancellationToken cancellationToken)
    {
        string address = string.IsNullOrWhiteSpace(query)
            ? $"/api/v1/commerce/wholesalers?page={page}"
            : $"/api/v1/commerce/wholesalers?query={Uri.EscapeDataString(query.Trim())}&page={page}";
        return SendAsync<WholesalerSearchDto>(token => httpClient.GetAsync(address, token), cancellationToken);
    }

    public Task<ApiResult<SalespersonAffiliationsDto>> GetSalespersonAffiliationsAsync(CancellationToken cancellationToken) =>
        SendAsync<SalespersonAffiliationsDto>(
            token => httpClient.GetAsync("/api/v1/commerce/me/wholesalers", token), cancellationToken);

    public Task<ApiResult<WholesalerAffiliationsDto>> GetWholesalerAffiliationsAsync(CancellationToken cancellationToken) =>
        SendAsync<WholesalerAffiliationsDto>(
            token => httpClient.GetAsync("/api/v1/commerce/me/affiliations", token), cancellationToken);

    public Task<ApiResult<Done>> RequestAffiliationAsync(
        Guid id, Guid businessId, string? note, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/commerce/affiliations/{id}", new { businessId, note }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> DecideAffiliationAsync(Guid id, bool accept, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/commerce/affiliations/{id}/decision", new { accept }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> EndAffiliationAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/commerce/affiliations/{id}/ending", content: null, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> PauseAccountAsync(CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync("/api/v1/members/me/pause", content: null, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> ReopenAccountAsync(CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync("/api/v1/members/me/reopen", content: null, token),
            Nothing, cancellationToken);

    public Task<ApiResult<EmailPreferencesDto>> GetEmailPreferencesAsync(CancellationToken cancellationToken) =>
        SendAsync<EmailPreferencesDto>(
            token => httpClient.GetAsync("/api/v1/alerts/email-preferences", token), cancellationToken);

    public Task<ApiResult<EmailPreferencesDto>> SaveEmailPreferencesAsync(
        EmailPreferencesDto preferences, CancellationToken cancellationToken) =>
        SendAsync<EmailPreferencesDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/alerts/email-preferences", preferences, token),
            cancellationToken);

    private Task<ApiResult<Done>> SendFormAsync(
        string address, ListingInput input, IEnumerable<(string Name, string Value)> others,
        CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                foreach ((string name, string? value) in others.Select(field => (field.Name, (string?)field.Value)).Concat(
                         [
                             ("title", input.Title), ("description", input.Description), ("quantity", input.Quantity),
                             ("useBy", input.UseBy), ("place", input.Place)
                         ]))
                    form.Add(new StringContent(value ?? ""), name);
                await AddPhotosAsync(form, input.Photos, token);
                return await httpClient.PutAsync(address, form, token);
            },
            Nothing, cancellationToken);

    private static async Task AddPhotosAsync(
        MultipartFormDataContent form, IEnumerable<IFormFile> photos, CancellationToken cancellationToken)
    {
        foreach (IFormFile photo in photos)
        {
            // In memory, because the call may be repeated and a stream can be read only once.
            using var copy = new MemoryStream();
            await photo.CopyToAsync(copy, cancellationToken);
            var file = new ByteArrayContent(copy.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "photos", "photo");
        }
    }

    private static Task<Done?> Nothing(HttpContent content, CancellationToken cancellationToken) =>
        Task.FromResult<Done?>(Done.Value);

    private static Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken) where T : class =>
        SendAsync(send, (content, token) => content.ReadFromJsonAsync<T>(token), cancellationToken);

    private static async Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, Func<HttpContent, CancellationToken, Task<T?>> read,
        CancellationToken cancellationToken) where T : class
    {
        try
        {
            using HttpResponseMessage response = await send(cancellationToken);
            return new ApiResult<T>(
                response.StatusCode,
                response.IsSuccessStatusCode ? await read(response.Content, cancellationToken) : null,
                response.StatusCode == HttpStatusCode.BadRequest
                    ? (await response.Content.ReadFromJsonAsync<Problem>(cancellationToken))?.Errors
                    : null);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException)
        {
            return new ApiResult<T>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<T>(null, null);
        }
    }

    private sealed record Problem(Dictionary<string, string[]>? Errors);
}
