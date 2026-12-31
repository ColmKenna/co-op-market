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

    public Task<ApiResult<GroupDetailsDto>> BuyingGroupAsync(Guid id, CancellationToken token) =>
        SendAsync<GroupDetailsDto>(ct => httpClient.GetAsync($"{Groups}/{id}", ct), token);

    public Task<ApiResult<Done>> JoinBuyingGroupAsync(Guid id, CancellationToken token) =>
        SendAsync(ct => httpClient.PostAsync($"{Groups}/{id}/join", null, ct), Nothing, token);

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
