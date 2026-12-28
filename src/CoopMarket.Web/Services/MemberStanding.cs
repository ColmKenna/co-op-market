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

    private readonly GenerationGuardedMemberCache<OwnSuspensionDto> _cache =
        new(cache, timeProvider, CacheKeyPrefix, CacheDuration);

    private Task<OwnSuspensionDto?>? _standing;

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
        if (!context.User.HasDisplayName())
            return false;

        if (_standing is { IsCompletedSuccessfully: true } completed)
            return completed.Result?.Current is not null;

        string? subject = MemberCacheRequest.SubjectOf(context.User);
        return subject is not null &&
               !MemberCacheRequest.BypassesCache(context.Request) &&
               _cache.TryGet(subject, out OwnSuspensionDto? cached) &&
               cached.Current is not null;
    }

    /// <summary>Fetches current standing directly from the API, bypassing and refreshing any cached entry.</summary>
    public async Task<OwnSuspensionDto?> RefreshAsync(HttpContext context, CancellationToken cancellationToken)
    {
        string? subject = MemberCacheRequest.SubjectOf(context.User);
        long generation = _cache.CaptureGeneration();
        OwnSuspensionDto? own = (await apiClient.GetOwnSuspensionAsync(cancellationToken)).Value;
        if (own is not null && subject is not null)
            _cache.SetIfCurrent(generation, subject, own);

        _standing = Task.FromResult(own);
        return own;
    }

    /// <summary>Drops any cached standing and in-flight fetch for the member after pause, delete, or reopen.</summary>
    public void Invalidate(ClaimsPrincipal user)
    {
        _standing = null;

        if (MemberCacheRequest.SubjectOf(user) is { } subject)
            _cache.Invalidate(subject);
    }

    /// <summary>
    ///     Drops all cached member standings and blocks in-flight reads from populating stale entries after an
    ///     administrator suspends or reinstates a member.
    /// </summary>
    public void InvalidateAll()
    {
        _standing = null;
        _cache.InvalidateAll();
    }

    private Task<OwnSuspensionDto?> FindStandingAsync(HttpContext context)
    {
        // An account without a public name has no profile, so nobody can suspend or pause it.
        if (!context.User.HasDisplayName())
            return Task.FromResult<OwnSuspensionDto?>(null);

        if (_standing is not null)
            return _standing;

        string? subject = MemberCacheRequest.SubjectOf(context.User);
        if (subject is not null &&
            !MemberCacheRequest.BypassesCache(context.Request) &&
            _cache.TryGet(subject, out OwnSuspensionDto? cached))
            return Task.FromResult<OwnSuspensionDto?>(cached);

        return _standing = AskAsync(subject, context.RequestAborted);
    }

    private async Task<OwnSuspensionDto?> AskAsync(string? subject, CancellationToken requestAborted)
    {
        long generation = _cache.CaptureGeneration();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(Patience);
        try
        {
            if ((await apiClient.GetOwnSuspensionAsync(timeout.Token)).Value is not { } standing)
                return null;

            if (subject is not null)
                _cache.SetIfCurrent(generation, subject, standing);

            return standing;
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            return null;
        }
    }
}
