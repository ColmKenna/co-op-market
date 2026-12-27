namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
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
}
