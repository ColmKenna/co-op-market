namespace CoopMarket.Web.Services;

/// <param name="Sub">The account's permanent ID.</param>
public sealed record CurrentUserDto(string? Sub);

/// <summary>Calls <c>CoopMarket.Api</c> as the signed-in user.</summary>
public sealed class CoopMarketApiClient(HttpClient httpClient)
{
    /// <summary>Returns <see langword="null" /> when the API can't answer.</summary>
    public async Task<CurrentUserDto?> GetCurrentUserAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync("/api/v1/me", cancellationToken);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CurrentUserDto>(cancellationToken)
                : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
