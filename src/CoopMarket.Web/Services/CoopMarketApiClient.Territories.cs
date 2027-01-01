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

    public Task<ApiResult<string>> AssignSalespersonToTerritoryAsync(
        Guid territoryId, Guid salespersonMemberId, CancellationToken cancellationToken) =>
        PostJsonRawAsync(
            $"/api/v1/commerce/territories/{territoryId}/assignments",
            new AssignTerritorySalespersonInput(salespersonMemberId),
            cancellationToken);

    public Task<ApiResult<Done>> RemoveSalespersonFromTerritoryAsync(
        Guid territoryId, Guid salespersonMemberId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/commerce/territories/{territoryId}/assignments/{salespersonMemberId}", token),
            Nothing,
            cancellationToken);

    public Task<ApiResult<SalespersonAssignedTerritoriesPageDto>> GetMyTerritoriesAsync(CancellationToken cancellationToken) =>
        SendAsync<SalespersonAssignedTerritoriesPageDto>(
            token => httpClient.GetAsync("/api/v1/commerce/me/territories", token), cancellationToken);
}
