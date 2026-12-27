using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Services;

/// <summary>Whether the signed-in member may take part. Briefly caches the API answer per member.</summary>
public sealed class MemberStanding(CoopMarketApiClient apiClient, IMemoryCache cache, TimeProvider timeProvider)
{
    /// <summary>How long a member's standing stays cached before asking the API again.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(20);

    /// <summary>Every page waits for the answer, so a slow API must not hold it up for long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private const string CacheKeyPrefix = "MemberStanding:";

    // A read started before a pause, delete, reopen, suspend, or reinstate must not restore stale standing.
    private static readonly ConditionalWeakTable<IMemoryCache, CacheState> States = new();

    private Task<OwnSuspensionDto?>? _standing;

    private CacheState State => States.GetOrCreateValue(cache);

    /// <returns>
    ///     Why the member is suspended, or null when they aren't or nobody knows. The API refuses what they may not do, so
    ///     this only decides what a page offers.
    /// </returns>
    public async Task<SuspensionNoticeDto?> FindSuspensionAsync(HttpContext context) =>
        (await FindStandingAsync(context))?.Current;

    /// <returns>When a paused account will be deleted, or null when the account isn't paused or nobody knows.</returns>
    public async Task<PauseNoticeDto?> FindPauseAsync(HttpContext context) =>
        (await FindStandingAsync(context))?.Paused;

    /// <summary>
    ///     Whether the member is already known to be suspended from this request or the standing cache, without
    ///     triggering an API call.
    /// </summary>
    public bool IsKnownSuspended(HttpContext context)
    {
        if (context.User.FindFirstValue("nickname") is not { Length: > 0 })
            return false;

        if (_standing is { IsCompletedSuccessfully: true } completed)
            return completed.Result?.Current is not null;

        string? subject = SubjectOf(context.User);
        return subject is not null &&
               !BypassesCache(context.Request) &&
               TryGetCached(subject, out OwnSuspensionDto cached) &&
               cached.Current is not null;
    }

    /// <summary>Fetches current standing directly from the API, bypassing and refreshing any cached entry.</summary>
    public async Task<OwnSuspensionDto?> RefreshAsync(HttpContext context, CancellationToken cancellationToken)
    {
        string? subject = SubjectOf(context.User);
        long generation = Volatile.Read(ref State.Generation);
        OwnSuspensionDto? own = (await apiClient.GetOwnSuspensionAsync(cancellationToken)).Value;
        if (own is not null && subject is not null)
            SetCached(generation, subject, own);

        _standing = Task.FromResult(own);
        return own;
    }

    /// <summary>Drops any cached standing and in-flight fetch for the member after pause, delete, or reopen.</summary>
    public void Invalidate(ClaimsPrincipal user)
    {
        _standing = null;

        if (SubjectOf(user) is not { } subject)
            return;

        CacheState state = State;
        lock (state.Lock)
        {
            Interlocked.Increment(ref state.Generation);
            cache.Remove(CacheKey(subject));
        }
    }

    /// <summary>
    ///     Drops all cached member standings and blocks in-flight reads from populating stale entries after an
    ///     administrator suspends or reinstates a member.
    /// </summary>
    public void InvalidateAll()
    {
        _standing = null;

        CacheState state = State;
        lock (state.Lock)
        {
            Interlocked.Increment(ref state.Generation);
            Interlocked.Increment(ref state.Epoch);
        }
    }

    private Task<OwnSuspensionDto?> FindStandingAsync(HttpContext context)
    {
        // An account without a public name has no profile, so nobody can suspend or pause it.
        if (context.User.FindFirstValue("nickname") is not { Length: > 0 })
            return Task.FromResult<OwnSuspensionDto?>(null);

        if (_standing is not null)
            return _standing;

        string? subject = SubjectOf(context.User);
        if (subject is not null && !BypassesCache(context.Request) && TryGetCached(subject, out OwnSuspensionDto cached))
            return Task.FromResult<OwnSuspensionDto?>(cached);

        return _standing = AskAsync(subject, context.RequestAborted);
    }

    private async Task<OwnSuspensionDto?> AskAsync(string? subject, CancellationToken requestAborted)
    {
        long generation = Volatile.Read(ref State.Generation);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(Patience);
        try
        {
            if ((await apiClient.GetOwnSuspensionAsync(timeout.Token)).Value is not { } standing)
                return null;

            if (subject is not null)
                SetCached(generation, subject, standing);

            return standing;
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            return null;
        }
    }

    private bool TryGetCached(string subject, out OwnSuspensionDto standing)
    {
        long epoch = Volatile.Read(ref State.Epoch);
        if (cache.TryGetValue(CacheKey(subject), out CachedStanding? cached) &&
            cached is not null &&
            cached.Epoch == epoch &&
            cached.ExpiresAtUtc > timeProvider.GetUtcNow())
        {
            standing = cached.Standing;
            return true;
        }

        standing = null!;
        return false;
    }

    private void SetCached(long generation, string subject, OwnSuspensionDto standing)
    {
        DateTimeOffset expiresAtUtc = timeProvider.GetUtcNow().Add(CacheDuration);
        CacheState state = State;
        lock (state.Lock)
        {
            if (generation == state.Generation)
                cache.Set(CacheKey(subject), new CachedStanding(standing, expiresAtUtc, state.Epoch), CacheDuration);
        }
    }

    private static bool BypassesCache(HttpRequest request) =>
        request.GetTypedHeaders().CacheControl is { NoCache: true } or { MaxAge.Ticks: <= 0 } ||
        request.Headers.Pragma.Any(value => string.Equals(value, "no-cache", StringComparison.OrdinalIgnoreCase));

    private static string? SubjectOf(ClaimsPrincipal user) =>
        user.FindFirstValue("sub") is { Length: > 0 } subject ? subject : null;

    private static string CacheKey(string subject) => $"{CacheKeyPrefix}{subject}";

    private sealed record CachedStanding(OwnSuspensionDto Standing, DateTimeOffset ExpiresAtUtc, long Epoch);

    private sealed class CacheState
    {
        public Lock Lock { get; } = new();
        public long Generation;
        public long Epoch;
    }
}
