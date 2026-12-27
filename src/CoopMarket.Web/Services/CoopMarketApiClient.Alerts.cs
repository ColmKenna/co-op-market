namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<AlertsDto>> GetAlertsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<AlertsDto>(token => httpClient.GetAsync($"/api/v1/alerts?page={page}", token), cancellationToken);

    public Task<ApiResult<UnseenDto>> CountUnseenAlertsAsync(CancellationToken cancellationToken) =>
        SendAsync<UnseenDto>(token => httpClient.GetAsync("/api/v1/alerts/unseen", token), cancellationToken);

    public Task<ApiResult<Done>> MarkAlertsSeenAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync("/api/v1/alerts/seen", new { ids }, token), Nothing, cancellationToken);

    public Task<ApiResult<EmailPreferencesDto>> GetEmailPreferencesAsync(CancellationToken cancellationToken) =>
        SendAsync<EmailPreferencesDto>(
            token => httpClient.GetAsync("/api/v1/alerts/email-preferences", token), cancellationToken);

    public Task<ApiResult<EmailPreferencesDto>> SaveEmailPreferencesAsync(
        EmailPreferencesDto preferences, CancellationToken cancellationToken) =>
        SendAsync<EmailPreferencesDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/alerts/email-preferences", preferences, token),
            cancellationToken);
}
