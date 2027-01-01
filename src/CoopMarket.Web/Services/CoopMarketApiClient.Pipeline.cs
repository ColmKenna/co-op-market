using System.Net;
using System.Text.Json;
using Polly;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<PipelineBoardDto>> GetPipelineBoardAsync(
        Guid? wholesalerId, CancellationToken cancellationToken)
    {
        string path = wholesalerId is { } id && id != Guid.Empty
            ? $"/api/v1/pipeline?wholesalerId={id}"
            : "/api/v1/pipeline";
        return SendAsync<PipelineBoardDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<string>> CreateOpportunityAsync(
        CreateOpportunityInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync("/api/v1/pipeline", input, cancellationToken);

    public Task<ApiResult<OpportunityDetailDto>> GetOpportunityDetailAsync(
        Guid id, CancellationToken cancellationToken) =>
        SendAsync<OpportunityDetailDto>(token => httpClient.GetAsync($"/api/v1/pipeline/{id}", token), cancellationToken);

    public async Task<ApiResult<string>> ChangeOpportunityStageAsync(
        Guid id, ChangeOpportunityStageInput input, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response =
                await httpClient.PutAsJsonAsync($"/api/v1/pipeline/{id}/stage", input, cancellationToken);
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
