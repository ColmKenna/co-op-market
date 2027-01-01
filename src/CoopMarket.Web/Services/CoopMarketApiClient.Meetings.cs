using System.Net;
using System.Text.Json;
using Polly;

namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<MeetingsViewDto>> GetMeetingsAsync(CancellationToken cancellationToken) =>
        SendAsync<MeetingsViewDto>(token => httpClient.GetAsync("/api/v1/meetings", token), cancellationToken);

    public Task<ApiResult<MeetingRetailerPageDto>> GetMeetingRetailersAsync(
        string? query, CancellationToken cancellationToken)
    {
        string path = string.IsNullOrWhiteSpace(query)
            ? "/api/v1/meetings/retailers"
            : $"/api/v1/meetings/retailers?query={Uri.EscapeDataString(query.Trim())}";
        return SendAsync<MeetingRetailerPageDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<MeetingProductOptionPageDto>> GetMeetingWholesalerProductsAsync(
        Guid wholesalerBusinessId, CancellationToken cancellationToken) =>
        SendAsync<MeetingProductOptionPageDto>(
            token => httpClient.GetAsync($"/api/v1/meetings/wholesaler-products?businessId={wholesalerBusinessId}", token),
            cancellationToken);

    public async Task<ApiResult<string>> SendMeetingRequestAsync(
        SendMeetingRequestInput input, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PostAsJsonAsync("/api/v1/meetings", input, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            Dictionary<string, string[]>? errors = response.StatusCode == HttpStatusCode.BadRequest && !string.IsNullOrWhiteSpace(body)
                ? JsonSerializer.Deserialize<Problem>(body)?.Errors
                : null;
            return new ApiResult<string>(response.StatusCode, body, errors);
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

    public Task<ApiResult<Done>> CancelMeetingAsync(
        Guid id, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/meetings/{id}/cancel", new CancelMeetingInput(reason), token),
            Nothing,
            cancellationToken);

    public Task<ApiResult<Done>> AcceptMeetingAsync(
        Guid id, bool confirmConflict, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/meetings/{id}/accept", new AcceptMeetingInput(confirmConflict), token),
            Nothing,
            cancellationToken);

    public Task<ApiResult<Done>> DeclineMeetingAsync(
        Guid id, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/meetings/{id}/decline", new DeclineMeetingInput(reason), token),
            Nothing,
            cancellationToken);

    public Task<ApiResult<string>> RescheduleMeetingAsync(
        Guid id, RescheduleMeetingInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync($"/api/v1/meetings/{id}/reschedule", input, cancellationToken);

    public Task<ApiResult<SalespersonCalendarDto>> GetMeetingCalendarAsync(
        string view, DateOnly date, string? region, CancellationToken cancellationToken)
    {
        string path = $"/api/v1/meetings/calendar?view={Uri.EscapeDataString(view)}&date={date:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(region))
            path += $"&region={Uri.EscapeDataString(region.Trim())}";
        return SendAsync<SalespersonCalendarDto>(token => httpClient.GetAsync(path, token), cancellationToken);
    }

    public Task<ApiResult<string>> CreateBlockedTimeAsync(
        CreateBlockedTimeInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync("/api/v1/meetings/blocked-time", input, cancellationToken);

    public Task<ApiResult<Done>> DeleteBlockedTimeAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/meetings/blocked-time/{id}", token), Nothing, cancellationToken);

    public Task<ApiResult<MeetingLogViewDto>> GetMeetingLogAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<MeetingLogViewDto>(token => httpClient.GetAsync($"/api/v1/meetings/{id}/log", token), cancellationToken);

    public async Task<ApiResult<string>> SaveMeetingLogAsync(
        Guid id, SavePostMeetingLogInput input, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PutAsJsonAsync($"/api/v1/meetings/{id}/log", input, cancellationToken);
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

    private async Task<ApiResult<string>> PostJsonRawAsync(
        string path, object body, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PostAsJsonAsync(path, body, cancellationToken);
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

    public Task<ApiResult<MeetingBriefingDto>> GetMeetingBriefingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<MeetingBriefingDto>(token => httpClient.GetAsync($"/api/v1/meetings/{id}/briefing", token), cancellationToken);

    public Task<ApiResult<Done>> SavePrivateNotesAsync(Guid id, string? notes, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/meetings/{id}/private-notes", new SavePrivateNotesInput(notes), token),
            Nothing,
            cancellationToken);

    public Task<ApiResult<ProductOutreachPageDto>> GetProductOutreachAsync(CancellationToken cancellationToken) =>
        SendAsync<ProductOutreachPageDto>(token => httpClient.GetAsync("/api/v1/meetings/outreach", token), cancellationToken);

    public Task<ApiResult<string>> SendProductOutreachAsync(
        SendProductOutreachInput input, CancellationToken cancellationToken) =>
        PostJsonRawAsync("/api/v1/meetings/outreach", input, cancellationToken);
}
