using CoopMarket.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CoopMarket.Security;

/// <summary>
///     Host-owned <see cref="IMemoryCache" />-backed security stamp cache and invalidator.
///     Caches non-empty security stamps for the short TTL configured in
///     <see cref="IdentityServerCachingOptions.SecurityStampExpirationSeconds" />, coalesces
///     concurrent cache misses per user, and guards against stale repopulation on invalidation.
/// </summary>
public sealed class MemorySecurityStampCache : ISecurityStampCache, ISecurityStampCacheInvalidator
{
    private const string CacheKeyPrefix = "SecurityStamp:";

    private readonly IMemoryCache _memoryCache;
    private readonly IdentityServerCachingOptions _cachingOptions;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, InFlightFetch> _inFlight = new(StringComparer.Ordinal);

    public MemorySecurityStampCache(
        IMemoryCache memoryCache,
        IOptions<IdentityServerCachingOptions> cachingOptions,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(memoryCache);
        ArgumentNullException.ThrowIfNull(cachingOptions);

        _memoryCache = memoryCache;
        _cachingOptions = cachingOptions.Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ValueTask<string?> GetOrFetchAsync(
        string userId,
        Func<CancellationToken, Task<string?>> fetchAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetchAsync);

        if (string.IsNullOrEmpty(userId))
            return ValueTask.FromResult<string?>(null);

        string key = CacheKey(userId);
        if (TryGetCachedStamp(key, out string? cachedStamp))
            return ValueTask.FromResult(cachedStamp);

        return FetchOrCoalesceAsync(userId, key, fetchAsync, cancellationToken);
    }

    public Task InvalidateUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
            return Task.CompletedTask;

        string key = CacheKey(userId);
        lock (_sync)
        {
            _memoryCache.Remove(key);

            if (_inFlight.TryGetValue(userId, out InFlightFetch? active))
            {
                active.IsInvalidated = true;
                _inFlight.Remove(userId);
            }
        }

        return Task.CompletedTask;
    }

    internal static string CacheKey(string userId) => $"{CacheKeyPrefix}{userId}";

    private async ValueTask<string?> FetchOrCoalesceAsync(
        string userId,
        string key,
        Func<CancellationToken, Task<string?>> fetchAsync,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            InFlightFetch fetch;
            bool isLeader;

            lock (_sync)
            {
                if (TryGetCachedStamp(key, out string? cachedStamp))
                    return cachedStamp;

                if (_inFlight.TryGetValue(userId, out InFlightFetch? existing))
                {
                    fetch = existing;
                    isLeader = false;
                }
                else
                {
                    fetch = new InFlightFetch(userId, key);
                    _inFlight[userId] = fetch;
                    isLeader = true;
                }
            }

            if (isLeader)
                return await RunLeaderFetchAsync(fetch, fetchAsync, cancellationToken);

            try
            {
                return await fetch.Completion.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The leader cancelled its scoped fetch while this caller remains active;
                // loop to re-check the cache or elect a new leader with this caller's delegate.
            }
        }
    }

    private async Task<string?> RunLeaderFetchAsync(
        InFlightFetch fetch,
        Func<CancellationToken, Task<string?>> fetchAsync,
        CancellationToken cancellationToken)
    {
        LeaderFetchOutcome outcome = default;

        try
        {
            string? stamp = await fetchAsync(cancellationToken);
            outcome = LeaderFetchOutcome.FromResult(stamp);
            return stamp;
        }
        catch (OperationCanceledException ex)
        {
            outcome = LeaderFetchOutcome.FromCanceled(ex, cancellationToken);
            throw;
        }
        catch (Exception ex)
        {
            outcome = LeaderFetchOutcome.FromFault(ex);
            throw;
        }
        finally
        {
            CompleteLeaderFetch(fetch, outcome);
        }
    }

    private void CompleteLeaderFetch(InFlightFetch fetch, LeaderFetchOutcome outcome)
    {
        lock (_sync)
        {
            if (_inFlight.TryGetValue(fetch.UserId, out InFlightFetch? current) && ReferenceEquals(current, fetch))
                _inFlight.Remove(fetch.UserId);

            if (outcome.Succeeded && !fetch.IsInvalidated)
                StoreStampLocked(fetch.CacheKey, outcome.Stamp);
        }

        ResolveCompletion(fetch.Completion, outcome);
    }

    private static void ResolveCompletion(TaskCompletionSource<string?> completion, LeaderFetchOutcome outcome)
    {
        if (outcome.Succeeded)
        {
            completion.TrySetResult(outcome.Stamp);
            return;
        }

        if (outcome.Fault is not null)
        {
            completion.TrySetException(outcome.Fault);
            _ = completion.Task.Exception;
            return;
        }

        completion.TrySetCanceled(outcome.CancellationToken);
    }

    private bool TryGetCachedStamp(string key, out string? stamp)
    {
        if (_memoryCache.TryGetValue(key, out CachedSecurityStamp? cached)
            && cached is not null
            && cached.ExpiresAtUtc > _timeProvider.GetUtcNow()
            && !string.IsNullOrEmpty(cached.SecurityStamp))
        {
            stamp = cached.SecurityStamp;
            return true;
        }

        stamp = null;
        return false;
    }

    private void StoreStampLocked(string key, string? stamp)
    {
        if (string.IsNullOrEmpty(stamp))
        {
            // Never cache missing/deleted users or null stamps as valid.
            _memoryCache.Remove(key);
            return;
        }

        TimeSpan ttl = TimeSpan.FromSeconds(_cachingOptions.SecurityStampExpirationSeconds);
        if (ttl > TimeSpan.Zero)
        {
            DateTimeOffset expiresAtUtc = _timeProvider.GetUtcNow().Add(ttl);
            _memoryCache.Set(
                key,
                new CachedSecurityStamp(stamp, expiresAtUtc),
                new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl });
        }
    }

    private sealed class InFlightFetch(string userId, string cacheKey)
    {
        public string UserId { get; } = userId;

        public string CacheKey { get; } = cacheKey;

        public TaskCompletionSource<string?> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsInvalidated { get; set; }
    }

    private readonly record struct LeaderFetchOutcome
    {
        public bool Succeeded { get; init; }

        public string? Stamp { get; init; }

        public Exception? Fault { get; init; }

        public CancellationToken CancellationToken { get; init; }

        public static LeaderFetchOutcome FromResult(string? stamp) =>
            new() { Succeeded = true, Stamp = stamp };

        public static LeaderFetchOutcome FromCanceled(OperationCanceledException canceled, CancellationToken fallbackToken) =>
            new()
            {
                CancellationToken = canceled.CancellationToken.CanBeCanceled
                    ? canceled.CancellationToken
                    : fallbackToken
            };

        public static LeaderFetchOutcome FromFault(Exception fault) =>
            new() { Fault = fault };
    }

    private sealed record CachedSecurityStamp(string SecurityStamp, DateTimeOffset ExpiresAtUtc);
}
