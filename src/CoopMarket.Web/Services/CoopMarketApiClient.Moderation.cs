namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    /// <summary>Reports something to the moderators. Safe to repeat with the same ID.</summary>
    public Task<ApiResult<ReportReceivedDto>> SendReportAsync(
        Guid id, ReportSubject subjectType, Guid subjectId, ReportReason? reason, string? details,
        CancellationToken cancellationToken) =>
        SendAsync<ReportReceivedDto>(
            token => httpClient.PutAsJsonAsync($"/api/v1/reports/{id}", new
            {
                subjectType = subjectType.ToString(),
                subjectId,
                reason = reason?.ToString(),
                details
            }, token),
            cancellationToken);

    public Task<ApiResult<OwnCaseDto>> GetOwnCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<OwnCaseDto>(token => httpClient.GetAsync($"/api/v1/reports/cases/{id}", token), cancellationToken);

    public Task<ApiResult<QueueDto>> GetCasesAsync(bool closed, int page, CancellationToken cancellationToken) =>
        SendAsync<QueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/cases?closed={(closed ? "true" : "false")}&page={page}", token),
            cancellationToken);

    public Task<ApiResult<CaseDto>> GetCaseAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<CaseDto>(token => httpClient.GetAsync($"/api/v1/moderation/cases/{id}", token), cancellationToken);

    public Task<ApiResult<Done>> RankCaseAsync(Guid id, Severity? severity, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync(
                $"/api/v1/moderation/cases/{id}/severity", new { severity = severity?.ToString() }, token),
            Nothing, cancellationToken);

    /// <summary>Reads a reported conversation. The API records each call for good.</summary>
    public Task<ApiResult<ReadMessageDto[]>> OpenConversationAsync(Guid caseId, CancellationToken cancellationToken) =>
        SendAsync<ReadMessageDto[]>(
            token => httpClient.PostAsync($"/api/v1/moderation/cases/{caseId}/conversation", null, token), cancellationToken);

    /// <param name="reportCount">How many reports the moderator saw.</param>
    public Task<ApiResult<Done>> CloseCaseAsync(
        Guid id, CaseOutcome? outcome, string? note, int reportCount, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync(
                $"/api/v1/moderation/cases/{id}/closing", new { outcome = outcome?.ToString(), note, reportCount }, token),
            Nothing, cancellationToken);

    /// <summary>What moderators passed on for an administrator to decide, longest waiting first.</summary>
    public Task<ApiResult<QueueDto>> GetEscalationsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<QueueDto>(
            token => httpClient.GetAsync($"/api/v1/moderation/escalations?page={page}", token), cancellationToken);

    /// <summary>Closes a case that a moderator passed on, without suspending the member.</summary>
    public Task<ApiResult<Done>> DeclineSuspensionAsync(Guid caseId, string? note, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsJsonAsync($"/api/v1/moderation/cases/{caseId}/review", new { note }, token), Nothing,
            cancellationToken);

    public Task<ApiResult<OwnSuspensionDto>> GetOwnSuspensionAsync(CancellationToken cancellationToken) =>
        SendAsync<OwnSuspensionDto>(token => httpClient.GetAsync("/api/v1/members/me/suspension", token), cancellationToken);

    public Task<ApiResult<RunningSuspensionsDto>> GetSuspensionsAsync(int page, CancellationToken cancellationToken) =>
        SendAsync<RunningSuspensionsDto>(
            token => httpClient.GetAsync($"/api/v1/suspensions?page={page}", token), cancellationToken);

    public Task<ApiResult<SuspensionHistoryDto>> GetSuspensionHistoryAsync(Guid memberId, CancellationToken cancellationToken) =>
        SendAsync<SuspensionHistoryDto>(
            token => httpClient.GetAsync($"/api/v1/members/{memberId}/suspensions", token), cancellationToken);

    /// <summary>Suspends a member. Safe to repeat with the same ID.</summary>
    /// <param name="caseId">The report that led to it, or null.</param>
    public Task<ApiResult<Done>> SuspendAsync(
        Guid id, Guid memberId, string? reason, string? privateNote, Guid? caseId, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/suspensions/{id}", new { memberId, reason, privateNote, caseId }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> ReinstateAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PostAsync($"/api/v1/suspensions/{id}/ending", content: null, token), Nothing, cancellationToken);
}
