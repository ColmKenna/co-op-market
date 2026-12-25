using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>
///     Prefetches and briefly caches how many unseen alerts the signed-in member has, so pages do not wait for the
///     count after their own work finishes.
/// </summary>
public sealed class UnseenAlerts(CoopMarketApiClient apiClient, IMemoryCache cache, TimeProvider timeProvider)
{
    /// <summary>How long an unseen alert count stays cached per member before asking the API again.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(20);

    /// <summary>Every page waits for the count, so a slow API must not hold it up for long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private const string CacheKeyPrefix = "UnseenAlerts:";

    // A read started before alerts are marked seen must not restore a stale count after invalidation.
    private static readonly Lock CacheLock = new();
    private static long _generation;

    private Task<int>? _inFlight;

    /// <summary>Starts fetching the count before a page handler runs, unless it is already cached or in flight.</summary>
    public void Prefetch(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            context.User.FindFirstValue("nickname") is not { Length: > 0 } ||
            _inFlight is not null)
            return;

        string? subject = SubjectOf(context.User);
        if (subject is not null && !BypassesCache(context.Request) && TryGetCached(subject, out _))
            return;

        _inFlight = FetchAsync(subject, context.RequestAborted);
    }

    /// <summary>Returns the cached count, awaits an in-flight prefetch, or fetches the count directly.</summary>
    public Task<int> GetCountAsync(HttpContext context)
    {
        if (context.User.FindFirstValue("nickname") is not { Length: > 0 })
            return Task.FromResult(0);

        string? subject = SubjectOf(context.User);
        if (subject is not null && !BypassesCache(context.Request) && TryGetCached(subject, out int cached))
            return Task.FromResult(cached);

        return _inFlight ??= FetchAsync(subject, context.RequestAborted);
    }

    /// <summary>Drops any cached count and in-flight prefetch for the member after alerts are marked seen.</summary>
    public void Invalidate(ClaimsPrincipal user)
    {
        _inFlight = null;

        if (SubjectOf(user) is not { } subject)
            return;

        lock (CacheLock)
        {
            Interlocked.Increment(ref _generation);
            cache.Remove(CacheKey(subject));
        }
    }

    private async Task<int> FetchAsync(string? subject, CancellationToken requestAborted)
    {
        long generation = Volatile.Read(ref _generation);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(Patience);

        try
        {
            if ((await apiClient.CountUnseenAlertsAsync(timeout.Token)).Value is not { } unseen)
                return 0;

            if (subject is not null)
                SetCached(generation, subject, unseen.Count);

            return unseen.Count;
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            // The link still works without the count.
            return 0;
        }
    }

    private bool TryGetCached(string subject, out int count)
    {
        if (cache.TryGetValue(CacheKey(subject), out CachedUnseenCount? cached) &&
            cached is not null &&
            cached.ExpiresAtUtc > timeProvider.GetUtcNow())
        {
            count = cached.Count;
            return true;
        }

        count = 0;
        return false;
    }

    private void SetCached(long generation, string subject, int count)
    {
        DateTimeOffset expiresAtUtc = timeProvider.GetUtcNow().Add(CacheDuration);
        lock (CacheLock)
        {
            if (generation == _generation)
                cache.Set(CacheKey(subject), new CachedUnseenCount(count, expiresAtUtc), CacheDuration);
        }
    }

    private static bool BypassesCache(HttpRequest request) =>
        request.GetTypedHeaders().CacheControl is { NoCache: true } or { MaxAge.Ticks: <= 0 } ||
        request.Headers.Pragma.Any(value => string.Equals(value, "no-cache", StringComparison.OrdinalIgnoreCase));

    private static string? SubjectOf(ClaimsPrincipal user) =>
        user.FindFirstValue("sub") is { Length: > 0 } subject ? subject : null;

    private static string CacheKey(string subject) => $"{CacheKeyPrefix}{subject}";

    private sealed record CachedUnseenCount(int Count, DateTimeOffset ExpiresAtUtc);
}
