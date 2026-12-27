using System.Net;
using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>
///     Caches the signed-in member's own profile per account (<c>sub</c> claim) in web memory, coalesces concurrent
///     misses per account, and supports write-through updates and eviction.
/// </summary>
public sealed class OwnProfileCache(
    IMemoryCache memoryCache,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider? timeProvider = null)
{
    /// <summary>How long a confirmed member profile stays cached in memory before refreshing from the API.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);

    private const string CacheKeyPrefix = "OwnProfile:";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Lock _locksGate = new();
    private readonly Dictionary<string, RefCountedLock> _keyLocks = new(StringComparer.Ordinal);

    // An in-flight fetch started before a write-through or invalidation must not overwrite newer state.
    private readonly Lock _cacheLock = new();
    private long _generation;

    /// <summary>
    ///     Returns the cached profile when available and not bypassed, otherwise coalesces concurrent fetches per
    ///     account and caches successful 2xx non-null responses.
    /// </summary>
    public async Task<ApiResult<MemberDto>> GetOrFetchAsync(
        Func<CancellationToken, Task<ApiResult<MemberDto>>> fetch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        HttpContext? context = httpContextAccessor.HttpContext;
        if (context is null || !TryGetCacheSubject(context.User, out string subject))
            return await fetch(cancellationToken);

        bool bypassCache = BypassesCache(context.Request);
        if (!bypassCache && TryGetCached(subject, out MemberDto? cached))
            return new ApiResult<MemberDto>(HttpStatusCode.OK, cached);

        RefCountedLock keyLock = AcquireKeyLock(subject);
        bool entered = false;
        try
        {
            await keyLock.Semaphore.WaitAsync(cancellationToken);
            entered = true;

            if (!bypassCache && TryGetCached(subject, out cached))
                return new ApiResult<MemberDto>(HttpStatusCode.OK, cached);

            long generation = Volatile.Read(ref _generation);
            ApiResult<MemberDto> result = await fetch(cancellationToken);
            if (result.Status is { } status &&
                (int)status is >= 200 and <= 299 &&
                result.Value is { } member)
            {
                SetCached(generation, subject, member);
            }

            return result;
        }
        finally
        {
            if (entered)
                keyLock.Semaphore.Release();

            ReleaseKeyLock(subject, keyLock);
        }
    }

    /// <summary>Synchronously checks whether the given user has a fresh cached profile.</summary>
    public bool HasCachedProfile(ClaimsPrincipal user) =>
        TryGetCacheSubject(user, out string subject) && TryGetCached(subject, out _);

    /// <summary>Writes through an updated profile for the current signed-in user.</summary>
    public void SetCurrent(MemberDto member)
    {
        ArgumentNullException.ThrowIfNull(member);

        HttpContext? context = httpContextAccessor.HttpContext;
        if (context is null || !TryGetCacheSubject(context.User, out string subject))
            return;

        DateTimeOffset expiresAtUtc = _timeProvider.GetUtcNow().Add(CacheDuration);
        lock (_cacheLock)
        {
            Interlocked.Increment(ref _generation);
            memoryCache.Set(CacheKey(subject), new CachedProfile(member, expiresAtUtc), CacheDuration);
        }
    }

    /// <summary>Evicts any cached profile for the current signed-in user.</summary>
    public void InvalidateCurrent()
    {
        if (httpContextAccessor.HttpContext?.User is { } user)
            Invalidate(user);
    }

    /// <summary>Evicts any cached profile for the given user.</summary>
    public void Invalidate(ClaimsPrincipal user)
    {
        if (user.FindFirstValue("sub") is { Length: > 0 } subject)
            Invalidate(subject);
    }

    /// <summary>Evicts any cached profile for the given account <c>sub</c> claim.</summary>
    public void Invalidate(string subject)
    {
        if (string.IsNullOrEmpty(subject))
            return;

        lock (_cacheLock)
        {
            Interlocked.Increment(ref _generation);
            memoryCache.Remove(CacheKey(subject));
        }
    }

    private bool TryGetCached(string subject, out MemberDto? member)
    {
        if (memoryCache.TryGetValue(CacheKey(subject), out CachedProfile? cached) &&
            cached is not null &&
            cached.ExpiresAtUtc > _timeProvider.GetUtcNow())
        {
            member = cached.Member;
            return true;
        }

        member = null;
        return false;
    }

    private void SetCached(long generation, string subject, MemberDto member)
    {
        DateTimeOffset expiresAtUtc = _timeProvider.GetUtcNow().Add(CacheDuration);
        lock (_cacheLock)
        {
            if (generation == _generation)
                memoryCache.Set(CacheKey(subject), new CachedProfile(member, expiresAtUtc), CacheDuration);
        }
    }

    private RefCountedLock AcquireKeyLock(string subject)
    {
        lock (_locksGate)
        {
            if (!_keyLocks.TryGetValue(subject, out RefCountedLock? entry))
            {
                entry = new RefCountedLock();
                _keyLocks[subject] = entry;
            }

            entry.RefCount++;
            return entry;
        }
    }

    private void ReleaseKeyLock(string subject, RefCountedLock entry)
    {
        SemaphoreSlim? toDispose = null;
        lock (_locksGate)
        {
            entry.RefCount--;
            if (entry.RefCount == 0)
            {
                _keyLocks.Remove(subject);
                toDispose = entry.Semaphore;
            }
        }

        toDispose?.Dispose();
    }

    private static bool TryGetCacheSubject(ClaimsPrincipal user, out string subject)
    {
        if (user.Identity?.IsAuthenticated == true &&
            user.FindFirstValue("nickname") is { Length: > 0 } &&
            user.FindFirstValue("sub") is { Length: > 0 } sub)
        {
            subject = sub;
            return true;
        }

        subject = "";
        return false;
    }

    private static bool BypassesCache(HttpRequest request) =>
        request.GetTypedHeaders().CacheControl is { NoCache: true } or { MaxAge.Ticks: <= 0 } ||
        request.Headers.Pragma.Any(value => string.Equals(value, "no-cache", StringComparison.OrdinalIgnoreCase));

    private static string CacheKey(string subject) => $"{CacheKeyPrefix}{subject}";

    private sealed class RefCountedLock
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount { get; set; }
    }

    private sealed record CachedProfile(MemberDto Member, DateTimeOffset ExpiresAtUtc);
}
