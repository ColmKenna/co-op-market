using System.Globalization;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    private const string Groups = "/api/v1/buying-groups";

    public Task<ApiResult<GroupPageDto>> BuyingGroupsAsync(bool mine, int page, CancellationToken token) =>
        SendAsync<GroupPageDto>(ct => httpClient.GetAsync(
            $"{Groups}?mine={mine}&page={page.ToString(CultureInfo.InvariantCulture)}", ct), token);

    public Task<ApiResult<GroupCreatedDto>> CreateBuyingGroupAsync(CreateGroupInput input, CancellationToken token) =>
        SendAsync<GroupCreatedDto>(ct => httpClient.PostAsJsonAsync(Groups, input, ct), token);

    public Task<ApiResult<GroupDetailsDto>> BuyingGroupAsync(Guid id, long? before, CancellationToken token)
    {
        var query = before is { } cursor ? QueryString.Create("before", cursor.ToString(CultureInfo.InvariantCulture)) : QueryString.Empty;
        return SendAsync<GroupDetailsDto>(ct => httpClient.GetAsync($"{Groups}/{id}{query}", ct), token);
    }

    public Task<ApiResult<Done>> PostGroupMessageAsync(Guid id, string text, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"{Groups}/{id}/messages", new { text }, ct), Nothing, token);

    public Task<ApiResult<Done>> JoinBuyingGroupAsync(Guid id, int? quantity, CancellationToken token)
    {
        var query = quantity is > 1
            ? QueryString.Create("quantity", quantity.Value.ToString(CultureInfo.InvariantCulture))
            : QueryString.Empty;
        return SendAsync(ct => httpClient.PostAsync($"{Groups}/{id}/join{query}", null, ct), Nothing, token);
    }

    public Task<ApiResult<Done>> TriggerBulkPurchaseRequestAsync(
        Guid id, TriggerBulkRequestInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"{Groups}/{id}/bulk-request", input, ct), Nothing, token);

    public Task<ApiResult<Done>> ReopenBulkPurchaseRequestAsync(
        Guid id, ReopenBulkRequestInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"{Groups}/{id}/bulk-request/reopen", input, ct), Nothing, token);

    public Task<ApiResult<Done>> DissolveBuyingGroupAsync(Guid id, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"{Groups}/{id}/dissolve", null, ct), Nothing, token);

    public Task<ApiResult<Done>> DismissGroupSuggestionAsync(Guid id, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"{Groups}/{id}/dismiss", null, ct), Nothing, token);

    public Task<ApiResult<Done>> OpenGroupVotingAsync(Guid id, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"{Groups}/{id}/voting/open", null, ct), Nothing, token);

    public Task<ApiResult<Done>> VoteGroupOfferAsync(Guid id, VoteOfferInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync($"{Groups}/{id}/vote", input, ct), Nothing, token);

    public Task<ApiResult<Done>> ConfirmGroupCommitmentAsync(
        Guid id, ConfirmCommitmentInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"{Groups}/{id}/commit", input, ct), Nothing, token);

    public Task<ApiResult<Done>> GroupShortfallDecisionAsync(Guid id, string decision, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync(
            $"{Groups}/{id}/shortfall-decision", new ShortfallDecisionInput(decision), ct), Nothing, token);

    public Task<ApiResult<Done>> SellerShortfallDecisionAsync(
        Guid requestId, string decision, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync(
            $"/api/v1/catalogue/me/group-requests/{requestId}/shortfall-decision",
            new ShortfallDecisionInput(decision), ct), Nothing, token);

    public Task<ApiResult<SellerGroupOrderPageDto>> SellerGroupOrdersAsync(CancellationToken token) =>
        SendAsync<SellerGroupOrderPageDto>(
            ct => httpClient.GetAsync("/api/v1/catalogue/me/group-orders", ct), token);

    public Task<ApiResult<Done>> UpdateGroupOrderStatusAsync(
        Guid orderId, UpdateGroupOrderStatusInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsJsonAsync(
            $"/api/v1/catalogue/me/group-orders/{orderId}/status", input, ct), Nothing, token);

    public Task<ApiResult<Done>> ConfirmGroupOrderReceiptAsync(Guid groupId, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"{Groups}/{groupId}/order/confirm-receipt", null, ct), Nothing, token);

    public Task<ApiResult<Done>> RaiseGroupOrderDisputeAsync(
        Guid groupId, RaiseGroupOrderDisputeInput input, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsJsonAsync($"{Groups}/{groupId}/order/dispute", input, ct), Nothing, token);

    public Task<ApiResult<SellerGroupRequestPageDto>> SellerGroupRequestsAsync(CancellationToken token) =>
        SendAsync<SellerGroupRequestPageDto>(
            ct => httpClient.GetAsync("/api/v1/catalogue/me/group-requests", ct), token);

    public Task<ApiResult<SellerOfferDto>> SubmitGroupOfferAsync(
        Guid requestId, SubmitGroupOfferInput input, CancellationToken token) =>
        SendAsync<SellerOfferDto>(
            ct => httpClient.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", input, ct), token);

    public Task<ApiResult<Done>> DeclineGroupRequestAsync(
        Guid requestId, DeclineGroupRequestInput input, CancellationToken token) =>
        SendAsync(
            ct => httpClient.PostAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/decline", input, ct),
            Nothing,
            token);

    public Task<ApiResult<Done>> SetGroupPreferenceAsync(Guid id, Guid productId, bool preferred, CancellationToken token) =>
        SendAsync(ct => httpClient.PutAsync($"{Groups}/{id}/preferences/{productId}?preferred={preferred}", null, ct), Nothing, token);

    public Task<ApiResult<SearchPageDto>> GroupProductsAsync(string? search, Guid? category, int page, CancellationToken token)
    {
        var query = QueryString.Create("number", page.ToString(CultureInfo.InvariantCulture));
        if (category is { } id)
            query = query.Add("category", id.ToString());
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Add("q", search.Trim());
        return SearchProductsAsync(query, token);
    }
}
