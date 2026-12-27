namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<OwnVerificationDto>> GetOwnVerificationAsync(CancellationToken cancellationToken) =>
        SendAsync<OwnVerificationDto>(
            token => httpClient.GetAsync("/api/v1/members/me/verifications", token), cancellationToken);

    /// <summary>Sends evidence of who the member is or where they live. Safe to repeat with the same ID.</summary>
    /// <param name="fullName">The name on their account, for the administrator to compare.</param>
    public Task<ApiResult<Done>> SendEvidenceAsync(
        Guid id, VerificationKind? kind, string? fullName, IReadOnlyList<IFormFile> photos, CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(kind?.ToString() ?? ""), "kind");
                form.Add(new StringContent(fullName ?? ""), "fullName");
                await AddPhotosAsync(form, photos, token);
                return await httpClient.PutAsync($"/api/v1/members/me/verifications/{id}", form, token);
            },
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> WithdrawEvidenceAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/members/me/verifications/{id}", token), Nothing, cancellationToken);

    public Task<ApiResult<VerificationQueueDto>> GetVerificationsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<VerificationQueueDto>(
            token => httpClient.GetAsync($"/api/v1/verifications?page={page}", token), cancellationToken);

    public Task<ApiResult<VerificationDto>> GetVerificationAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<VerificationDto>(token => httpClient.GetAsync($"/api/v1/verifications/{id}", token), cancellationToken);

    /// <summary>Reads a picture that a member sent as evidence. The API records each call for good.</summary>
    public Task<ApiResult<byte[]>> GetEvidenceAsync(Guid id, Guid pictureId, CancellationToken cancellationToken) =>
        SendAsync<byte[]>(
            token => httpClient.GetAsync($"/api/v1/verifications/{id}/pictures/{pictureId}", token),
            async (content, token) => await content.ReadAsByteArrayAsync(token), cancellationToken);

    public Task<ApiResult<Done>> DecideVerificationAsync(
        Guid id, bool isApproved, string? reason, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/verifications/{id}/decision", new { isApproved, reason }, token),
            Nothing, cancellationToken);
}
