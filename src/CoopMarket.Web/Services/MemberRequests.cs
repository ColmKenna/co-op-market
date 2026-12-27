namespace CoopMarket.Web.Services;

/// <summary>
///     Deduplicates <c>GET /api/v1/requests</c> within a single HTTP request across page handlers, prefetches, and
///     layout components.
/// </summary>
public sealed class MemberRequests(CoopMarketApiClient apiClient)
{
    private Task<ApiResult<RequestSummaryDto[]>>? _requests;

    /// <summary>Starts fetching the member's requests before a page handler runs, unless already started.</summary>
    public void Prefetch(CancellationToken requestAborted) =>
        _requests ??= apiClient.GetRequestsAsync(listingId: null, requestAborted);

    /// <summary>Returns the request-scoped requests task, starting the fetch if needed.</summary>
    public Task<ApiResult<RequestSummaryDto[]>> GetAllAsync(CancellationToken cancellationToken) =>
        _requests ??= apiClient.GetRequestsAsync(listingId: null, cancellationToken);
}
