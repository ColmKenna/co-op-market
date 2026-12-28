using System.Diagnostics.CodeAnalysis;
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

    private readonly ProfileCache<MemberDto> _profiles =
        new(memoryCache, httpContextAccessor, timeProvider ?? TimeProvider.System, "OwnProfile:", CacheDuration);

    public Task<ApiResult<MemberDto>> GetOrFetchAsync(
        Func<CancellationToken, Task<ApiResult<MemberDto>>> fetch, CancellationToken cancellationToken) =>
        _profiles.GetOrFetchAsync(fetch, cancellationToken);

    public bool HasCachedProfile(ClaimsPrincipal user) => _profiles.HasCachedProfile(user);
    public void SetCurrent(MemberDto member) => _profiles.SetCurrent(member);
    public void InvalidateCurrent() => _profiles.InvalidateCurrent();
    public void Invalidate(ClaimsPrincipal user) => _profiles.Invalidate(user);
    public void Invalidate(string subject) => _profiles.Invalidate(subject);
}

/// <summary>Coalesces profile reads by account. Mutations supersede any in-flight fetch.</summary>
internal sealed class ProfileCache<T>(
    IMemoryCache memoryCache, IHttpContextAccessor httpContextAccessor, TimeProvider timeProvider,
    string prefix, TimeSpan duration) where T : class
{
    private readonly GenerationGuardedMemberCache<T> _cache = new(memoryCache, timeProvider, prefix, duration);
    private readonly Lock _locksGate = new();
    private readonly Dictionary<string, RefCountedLock> _keyLocks = new(StringComparer.Ordinal);

    /// <summary>
    ///     Returns the cached profile when available and not bypassed, otherwise coalesces concurrent fetches per
    ///     account and caches successful 2xx non-null responses.
    /// </summary>
    public async Task<ApiResult<T>> GetOrFetchAsync(
        Func<CancellationToken, Task<ApiResult<T>>> fetch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        HttpContext? context = httpContextAccessor.HttpContext;
        if (context is null || !TryGetCacheSubject(context.User, out string subject))
            return await fetch(cancellationToken);

        bool bypassCache = MemberCacheRequest.BypassesCache(context.Request);
        if (!bypassCache && _cache.TryGet(subject, out T? cached))
            return new ApiResult<T>(HttpStatusCode.OK, cached);

        return await FetchAndCacheUnderLockAsync(subject, bypassCache, fetch, cancellationToken);
    }

    /// <summary>Synchronously checks whether the given user has a fresh cached profile.</summary>
    public bool HasCachedProfile(ClaimsPrincipal user) =>
        TryGetCacheSubject(user, out string subject) && _cache.TryGet(subject, out _);

    /// <summary>Writes through an updated profile for the current signed-in user.</summary>
    public void SetCurrent(T member)
    {
        ArgumentNullException.ThrowIfNull(member);

        HttpContext? context = httpContextAccessor.HttpContext;
        if (context is null || !TryGetCacheSubject(context.User, out string subject))
            return;

        _cache.SetAndAdvance(subject, member);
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
        if (MemberCacheRequest.SubjectOf(user) is { } subject)
            Invalidate(subject);
    }

    /// <summary>Evicts any cached profile for the given account <c>sub</c> claim.</summary>
    public void Invalidate(string subject) => _cache.Invalidate(subject);

    private async Task<ApiResult<T>> FetchAndCacheUnderLockAsync(
        string subject,
        bool bypassCache,
        Func<CancellationToken, Task<ApiResult<T>>> fetch,
        CancellationToken cancellationToken)
    {
        RefCountedLock keyLock = AcquireKeyLock(subject);
        bool entered = false;
        try
        {
            await keyLock.Semaphore.WaitAsync(cancellationToken);
            entered = true;

            if (!bypassCache && _cache.TryGet(subject, out T? cached))
                return new ApiResult<T>(HttpStatusCode.OK, cached);

            long generation = _cache.CaptureGeneration();
            ApiResult<T> result = await fetch(cancellationToken);
            if (IsCacheableSuccess(result, out T? member))
                _cache.SetIfCurrent(generation, subject, member);

            return result;
        }
        finally
        {
            if (entered)
                keyLock.Semaphore.Release();

            ReleaseKeyLock(subject, keyLock);
        }
    }

    private static bool IsCacheableSuccess(ApiResult<T> result, [NotNullWhen(true)] out T? member)
    {
        if (result.Status is { } status && (int)status is >= 200 and <= 299 && result.Value is { } value)
        {
            member = value;
            return true;
        }

        member = null;
        return false;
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
            user.HasDisplayName() &&
            MemberCacheRequest.SubjectOf(user) is { } sub)
        {
            subject = sub;
            return true;
        }

        subject = "";
        return false;
    }

    private sealed class RefCountedLock
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount { get; set; }
    }
}
