namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<CommerceProfileDto>> GetCommerceProfileAsync(CancellationToken cancellationToken) =>
        commerceProfileCache is null
            ? FetchCommerceProfileAsync(cancellationToken)
            : commerceProfileCache.GetOrFetchAsync(FetchCommerceProfileAsync, cancellationToken);

    private Task<ApiResult<CommerceProfileDto>> FetchCommerceProfileAsync(CancellationToken cancellationToken) =>
        SendAsync<CommerceProfileDto>(token => httpClient.GetAsync("/api/v1/commerce/me", token), cancellationToken);

    public async Task<ApiResult<CommerceProfileDto>> SaveCommerceRolesAsync(
        IReadOnlyList<CommerceRole> roles, CommerceRole? defaultRole, CancellationToken cancellationToken)
    {
        var result = await SendAsync<CommerceProfileDto>(
            token => httpClient.PutAsJsonAsync(
                "/api/v1/commerce/me/roles",
                new { roles = roles.Select(role => role.ToString()).ToArray(), defaultRole = defaultRole?.ToString() },
                token),
            cancellationToken);

        if (result.Status is { } status && (int)status is >= 200 and <= 299 && result.Value is { } profile)
            commerceProfileCache?.SetCurrent(profile);
        return result;
    }

    public async Task<ApiResult<BusinessProfileDto>> SaveBusinessProfileAsync(
        BusinessProfileInput input, CancellationToken cancellationToken)
    {
        var result = await SendAsync<BusinessProfileDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/commerce/me/business", input, token),
            cancellationToken);

        if (result.Status is { } status && (int)status is >= 200 and <= 299)
            commerceProfileCache?.InvalidateCurrent();
        return result;
    }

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

    private static string AffiliationPages(int activePage, int pendingPage) =>
        activePage == 1 && pendingPage == 1 ? "" : $"?activePage={activePage}&pendingPage={pendingPage}";

    public Task<ApiResult<SalespersonAffiliationsDto>> GetSalespersonAffiliationsAsync(
        CancellationToken cancellationToken, int activePage = 1, int pendingPage = 1) =>
        SendAsync<SalespersonAffiliationsDto>(
            token => httpClient.GetAsync("/api/v1/commerce/me/wholesalers" + AffiliationPages(activePage, pendingPage), token), cancellationToken);

    public Task<ApiResult<WholesalerAffiliationsDto>> GetWholesalerAffiliationsAsync(
        CancellationToken cancellationToken, int activePage = 1, int pendingPage = 1) =>
        SendAsync<WholesalerAffiliationsDto>(
            token => httpClient.GetAsync("/api/v1/commerce/me/affiliations" + AffiliationPages(activePage, pendingPage), token), cancellationToken);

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
}
