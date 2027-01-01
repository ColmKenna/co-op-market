using System.Net;
using System.Text.Json;
using Polly;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<TerritoriesViewDto>> GetTerritoriesAsync(CancellationToken cancellationToken) =>
        SendAsync<TerritoriesViewDto>(token => httpClient.GetAsync("/api/v1/commerce/territories", token), cancellationToken);

    public Task<ApiResult<string>> CreateTerritoryAsync(
        SaveTerritoryInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync("/api/v1/commerce/territories", input, cancellationToken);

    public async Task<ApiResult<string>> UpdateTerritoryAsync(
        Guid id, SaveTerritoryInput input, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response =
                await httpClient.PutAsJsonAsync($"/api/v1/commerce/territories/{id}", input, cancellationToken);
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            Dictionary<string, string[]>? errors = response.StatusCode == HttpStatusCode.BadRequest && !string.IsNullOrWhiteSpace(text)
                ? JsonSerializer.Deserialize<Problem>(text)?.Errors
                : null;
            return new ApiResult<string>(response.StatusCode, text, errors);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException)
        {
            return new ApiResult<string>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<string>(null, null);
        }
    }

    public Task<ApiResult<string>> DeactivateTerritoryAsync(Guid id, CancellationToken cancellationToken) =>
        PostJsonRawAsync($"/api/v1/commerce/territories/{id}/deactivate", new { }, cancellationToken);
}
