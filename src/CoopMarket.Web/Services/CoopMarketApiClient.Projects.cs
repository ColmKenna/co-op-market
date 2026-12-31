namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<MemberProjectsDto>> GetProjectsAsync(Guid memberId, int page, CancellationToken cancellationToken) =>
        SendAsync<MemberProjectsDto>(
            token => httpClient.GetAsync($"/api/v1/projects?memberId={memberId}&page={page}", token),
            cancellationToken);

    public Task<ApiResult<MemberCommitmentDto[]>> GetMyCommitmentsAsync(CancellationToken cancellationToken) =>
        SendAsync<MemberCommitmentDto[]>(
            token => httpClient.GetAsync("/api/v1/projects/mine", token),
            cancellationToken);

    public Task<ApiResult<NearbyProjectsDto>> GetNearbyProjectsAsync(
        string place, int radiusKm, bool openOnly, int page, CancellationToken cancellationToken) =>
        SendAsync<NearbyProjectsDto>(
            token => httpClient.GetAsync(
                $"/api/v1/projects/nearby?place={Uri.EscapeDataString(place)}&radiusKm={radiusKm}&page={page}" +
                (openOnly ? "&openOnly=true" : ""), token),
            cancellationToken);

    public Task<ApiResult<ProjectDto>> GetProjectAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ProjectDto>(token => httpClient.GetAsync($"/api/v1/projects/{id}", token), cancellationToken);

    /// <summary>Publishes a community project. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> PublishProjectAsync(Guid id, ProjectInput input, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/projects/{id}", input, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> CommitToProjectAsync(Guid id, string? note, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/projects/{id}/commitments", new { note }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> JoinProjectWaitlistAsync(Guid id, string? note, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/projects/{id}/waitlist", new { note }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> WithdrawProjectCommitmentAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.DeleteAsync($"/api/v1/projects/{id}/commitments/mine", token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> CloseProjectAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/projects/{id}/close", content: null, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> CancelProjectAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/projects/{id}/cancel", content: null, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> SaveProjectReviewAsync(
        Guid projectId, Guid subjectId, int? rating, string? comment, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/projects/{projectId}/reviews/{subjectId}",
                new { rating, comment },
                token),
            Nothing, cancellationToken);
}
