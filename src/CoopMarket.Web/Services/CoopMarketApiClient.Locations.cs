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

    public Task<ApiResult<MyLocationsViewDto>> GetMyLocationsAsync(
        string? query, CancellationToken cancellationToken)
    {
        string path = string.IsNullOrWhiteSpace(query)
            ? "/api/v1/locations/mine"
            : $"/api/v1/locations/mine?query={Uri.EscapeDataString(query.Trim())}";
        return SendAsync<MyLocationsViewDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<SalespersonLocationSearchPageDto>> SearchSalespersonLocationsAsync(
        string? query, Guid? wholesalerId, CancellationToken cancellationToken)
    {
        var qs = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(query))
            qs.Add($"query={Uri.EscapeDataString(query.Trim())}");
        if (wholesalerId is { } wid && wid != Guid.Empty)
            qs.Add($"wholesalerId={wid}");
        string path = qs.Count == 0 ? "/api/v1/locations/search" : $"/api/v1/locations/search?{string.Join('&', qs)}";
        return SendAsync<SalespersonLocationSearchPageDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<string>> SelfAssignLocationAsync(Guid locationId, CancellationToken cancellationToken) =>
        PostJsonRawAsync($"/api/v1/locations/mine/{locationId}", new { }, cancellationToken);

    public Task<ApiResult<Done>> RemoveMyLocationAsync(
        Guid locationId, bool confirmAdminAssigned, CancellationToken cancellationToken)
    {
        string path = confirmAdminAssigned
            ? $"/api/v1/locations/mine/{locationId}?confirmAdminAssigned=true"
            : $"/api/v1/locations/mine/{locationId}";
        return SendAsync(token => httpClient.DeleteAsync(path, token), Nothing, cancellationToken);
    }

    public Task<ApiResult<LocationVisitHistoryDto>> GetLocationVisitsAsync(
        Guid locationId, CancellationToken cancellationToken) =>
        SendAsync<LocationVisitHistoryDto>(
            token => httpClient.GetAsync($"/api/v1/locations/{locationId}/visits", token), cancellationToken);

    public Task<ApiResult<string>> LogLocationVisitAsync(
        Guid locationId, LogLocationVisitInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync($"/api/v1/locations/{locationId}/visits", input, cancellationToken);

    public Task<ApiResult<string>> LinkOrderToVisitAsync(
        Guid locationId, Guid visitId, Guid orderId, CancellationToken cancellationToken) =>
        PostJsonRawAsync($"/api/v1/locations/{locationId}/visits/{visitId}/link-order", new { orderId }, cancellationToken);
}
