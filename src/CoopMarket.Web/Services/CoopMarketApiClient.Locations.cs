using System.Net;
using System.Text.Json;
using Polly;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<WholesalerLocationsViewDto>> GetWholesalerLocationsAsync(CancellationToken cancellationToken) =>
        SendAsync<WholesalerLocationsViewDto>(
            token => httpClient.GetAsync("/api/v1/commerce/locations", token), cancellationToken);

    public Task<ApiResult<string>> CreateTradeLocationAsync(
        CreateTradeLocationInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync("/api/v1/commerce/locations", input, cancellationToken);

    public async Task<ApiResult<string>> AssignPrimarySalespersonAsync(
        Guid locationId, Guid? salespersonMemberId, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PutAsJsonAsync(
                $"/api/v1/commerce/locations/{locationId}/primary-salesperson",
                new AssignPrimarySalespersonInput(salespersonMemberId),
                cancellationToken);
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
}
