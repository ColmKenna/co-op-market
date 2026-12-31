namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    /// <summary>Creates the signed-in member's profile the first time, and returns it unchanged after that.</summary>
    public Task<ApiResult<MemberDto>> EnsureOwnProfileAsync(string displayName, CancellationToken cancellationToken) =>
        ownProfileCache is null
            ? FetchOwnProfileAsync(displayName, cancellationToken)
            : ownProfileCache.GetOrFetchAsync(token => FetchOwnProfileAsync(displayName, token), cancellationToken);

    private Task<ApiResult<MemberDto>> FetchOwnProfileAsync(string displayName, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me", new { displayName }, token), cancellationToken);

    /// <summary>
    ///     Starts deleting the signed-in member's account for good. The answer is 401 when they signed in too long ago, 409
    ///     when something isn't finished with another member, and 403 for the staff. Safe to repeat.
    /// </summary>
    public async Task<ApiResult<Done>> DeleteAccountAsync(CancellationToken cancellationToken)
    {
        ApiResult<Done> result = await SendAsync(
            token => httpClient.DeleteAsync("/api/v1/members/me", token), Nothing, cancellationToken);
        if (result.Status is { } status && (int)status is >= 200 and <= 299)
        {
            ownProfileCache?.InvalidateCurrent();
            commerceProfileCache?.InvalidateCurrent();
        }
        return result;
    }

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

    /// <summary>Grants or removes the Community Champion designation (administrators only).</summary>
    public Task<ApiResult<Done>> SetCommunityChampionAsync(Guid id, bool isChampion, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/members/{id}/champion", new { isChampion }, token),
            Nothing, cancellationToken);

    /// <summary>Everyone the signed-in member blocked.</summary>
    public Task<ApiResult<BlockDto[]>> GetBlocksAsync(CancellationToken cancellationToken) =>
        SendAsync<BlockDto[]>(token => httpClient.GetAsync("/api/v1/members/me/blocks", token), cancellationToken);

    /// <summary>Blocks a member, who isn't told. Safe to repeat.</summary>
    public Task<ApiResult<Done>> BlockAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PutAsync($"/api/v1/members/{id}/block", content: null, token), Nothing, cancellationToken);

    /// <summary>Safe to repeat.</summary>
    public Task<ApiResult<Done>> UnblockAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/members/{id}/block", token), Nothing, cancellationToken);

    public async Task<ApiResult<MemberDto>> SetAreaAsync(string? place, CancellationToken cancellationToken)
    {
        ApiResult<MemberDto> result = await SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me/area", new { place }, token), cancellationToken);
        if (result.Status is { } status && (int)status is >= 200 and <= 299 && result.Value is { } member)
            ownProfileCache?.SetCurrent(member);
        return result;
    }

    public Task<ApiResult<AreaPromptDto>> TakeAreaPromptAsync(CancellationToken cancellationToken) =>
        SendAsync<AreaPromptDto>(
            token => httpClient.PostAsync("/api/v1/members/me/area-prompt", content: null, token), cancellationToken);

    /// <summary>The names of the places people can choose from.</summary>
    public Task<ApiResult<string[]>> GetPlacesAsync(CancellationToken cancellationToken) =>
        placesCache is null
            ? FetchPlacesAsync(cancellationToken)
            : placesCache.GetOrFetchAsync(FetchPlacesAsync, cancellationToken);

    /// <summary>The signed-in account, as the API sees it.</summary>
    public Task<ApiResult<AccountDto>> GetAccountAsync(CancellationToken cancellationToken) =>
        SendAsync<AccountDto>(token => httpClient.GetAsync("/api/v1/me", token), cancellationToken);

    public Task<ApiResult<Done>> PauseAccountAsync(CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync("/api/v1/members/me/pause", content: null, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> ReopenAccountAsync(CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync("/api/v1/members/me/reopen", content: null, token),
            Nothing, cancellationToken);

    private Task<ApiResult<string[]>> FetchPlacesAsync(CancellationToken cancellationToken) =>
        SendAsync<string[]>(token => httpClient.GetAsync("/api/v1/places", token), cancellationToken);
}
