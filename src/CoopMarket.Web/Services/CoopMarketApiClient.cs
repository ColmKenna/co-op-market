using System.Net;

namespace CoopMarket.Web.Services;

public sealed record MemberDto(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc);

/// <param name="Status"><see langword="null" /> when the API could not be reached.</param>
public sealed record ApiResult<T>(HttpStatusCode? Status, T? Value) where T : class;

/// <summary>Calls <c>CoopMarket.Api</c> as the signed-in user.</summary>
public sealed class CoopMarketApiClient(HttpClient httpClient)
{
    /// <summary>Creates the signed-in member's profile the first time, and returns it unchanged after that.</summary>
    public Task<ApiResult<MemberDto>> EnsureOwnProfileAsync(string displayName, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me", new { displayName }, token), cancellationToken);

    public Task<ApiResult<MemberDto>> GetMemberAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(token => httpClient.GetAsync($"/api/v1/members/{id}", token), cancellationToken);

    private static async Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken) where T : class
    {
        try
        {
            using HttpResponseMessage response = await send(cancellationToken);
            return new ApiResult<T>(
                response.StatusCode,
                response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(cancellationToken) : null);
        }
        catch (HttpRequestException)
        {
            return new ApiResult<T>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<T>(null, null);
        }
    }
}
