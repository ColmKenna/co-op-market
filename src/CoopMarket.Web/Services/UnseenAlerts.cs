using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

public sealed record UnseenSummary(int Count, IReadOnlyList<AlertDto> Recent)
{
    public static readonly UnseenSummary Empty = new(0, []);
}

/// <summary>
///     Prefetches and briefly caches how many unseen alerts (and the newest few) the signed-in member has, so pages do
///     not wait for them after their own work finishes.
/// </summary>
public sealed class UnseenAlerts(CoopMarketApiClient apiClient, IMemoryCache cache, TimeProvider timeProvider)
{
    /// <summary>How long an unseen alert count stays cached per member before asking the API again.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(20);

    /// <summary>Every page waits for the count, so a slow API must not hold it up for long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private const string CacheKeyPrefix = "UnseenAlerts:";

    private readonly GenerationGuardedMemberCache<UnseenSummary> _cache =
        new(cache, timeProvider, CacheKeyPrefix, CacheDuration);

    private Task<UnseenSummary>? _inFlight;

    /// <summary>Starts fetching the count before a page handler runs, unless it is already cached or in flight.</summary>
    public void Prefetch(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            !context.User.HasDisplayName() ||
            _inFlight is not null)
            return;

        string? subject = MemberCacheRequest.SubjectOf(context.User);
        if (subject is not null && !MemberCacheRequest.BypassesCache(context.Request) && _cache.TryGet(subject, out _))
            return;

        _inFlight = FetchAsync(subject, context.RequestAborted);
    }

    /// <summary>Returns the cached summary, awaits an in-flight prefetch, or fetches it directly.</summary>
    public Task<UnseenSummary> GetSummaryAsync(HttpContext context)
    {
        if (!context.User.HasDisplayName())
            return Task.FromResult(UnseenSummary.Empty);

        string? subject = MemberCacheRequest.SubjectOf(context.User);
        if (subject is not null &&
            !MemberCacheRequest.BypassesCache(context.Request) &&
            _cache.TryGet(subject, out UnseenSummary? cached))
            return Task.FromResult(cached);

        return _inFlight ??= FetchAsync(subject, context.RequestAborted);
    }

    /// <summary>Returns the cached count, awaits an in-flight prefetch, or fetches the count directly.</summary>
    public async Task<int> GetCountAsync(HttpContext context) => (await GetSummaryAsync(context)).Count;

    /// <summary>Drops any cached count and in-flight prefetch for the member after alerts are marked seen.</summary>
    public void Invalidate(ClaimsPrincipal user)
    {
        _inFlight = null;

        if (MemberCacheRequest.SubjectOf(user) is { } subject)
            _cache.Invalidate(subject);
    }

    private async Task<UnseenSummary> FetchAsync(string? subject, CancellationToken requestAborted)
    {
        long generation = _cache.CaptureGeneration();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(Patience);

        try
        {
            if ((await apiClient.CountUnseenAlertsAsync(timeout.Token)).Value is not { } unseen)
                return UnseenSummary.Empty;

            var summary = new UnseenSummary(unseen.Count, unseen.Recent ?? []);
            if (subject is not null)
                _cache.SetIfCurrent(generation, subject, summary);

            return summary;
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            // The dropdown still works without the count or recent items.
            return UnseenSummary.Empty;
        }
    }
}
