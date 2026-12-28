using System.Globalization;
using System.Security.Claims;
using CoopMarket.Web.Services;
using CoopMarket.Web.Sessions.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Sessions;

/// <summary>
///     Remembers which sessions have ended. The session itself is in the browser's cookie, so without this a
///     copy of the cookie would keep working.
/// </summary>
internal sealed class EndedSessions(
    SessionsDbContext db,
    IMemoryCache memoryCache,
    TimeProvider timeProvider,
    OwnProfileCache? ownProfileCache = null,
    CommerceProfileCache? commerceProfileCache = null)
{
    /// <summary>How long a session lasts after the last visit, if the member asked to be remembered.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    /// <summary>How long ended-session lookups stay cached in memory before re-checking SQL Server.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

    private const string CacheKeyPrefix = "EndedSession:";

    // A read started before logout must not restore a stale cache entry after invalidation.
    private static readonly Lock CacheLock = new();
    private static long _generation;

    /// <summary>Maximum number of expired rows deleted in one cleanup pass.</summary>
    public const int DefaultCleanupBatchSize = 500;

    /// <summary>
    ///     Checks a signed-in person's session. One without the usual claims can't be checked, so it has ended.
    ///     The time matters for a single session too, because the sign-in server keeps a session's ID when the
    ///     same person enters their password again.
    /// </summary>
    public async Task<bool> HasEndedAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (!TryGetSessionClaims(user, out string session, out string account, out DateTimeOffset signedInAtUtc))
            return true;

        CacheLookupResult cached = CheckCache(session, account, signedInAtUtc);
        if (cached.HasEnded is { } hasEnded)
            return hasEnded;

        return await LoadAndCacheMissingAsync(session, account, signedInAtUtc, cached, cancellationToken);
    }

    /// <summary>Ends the session that a signed-in person is using.</summary>
    public async Task EndAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        ownProfileCache?.Invalidate(user);
        commerceProfileCache?.Invalidate(user);

        if (user.FindFirstValue("sid") is not { } sessionId || SignedInAt(user) is not { } signedInAtUtc)
            return;

        // The sign-in server's clock set the sign-in time, and may be ahead of this one.
        DateTimeOffset now = timeProvider.GetUtcNow();
        await EndAsync(sessionId, now > signedInAtUtc ? now : signedInAtUtc, cancellationToken);
    }

    /// <summary>Ends a session, unless the password was entered again after a moment.</summary>
    public Task EndAsync(string sessionId, DateTimeOffset untilUtc, CancellationToken cancellationToken) =>
        SaveAsync(SessionKey(sessionId), untilUtc, cancellationToken);

    /// <summary>Ends every session of an account that began by a moment. Later ones carry on.</summary>
    public async Task EndAllAsync(string accountId, DateTimeOffset untilUtc, CancellationToken cancellationToken)
    {
        ownProfileCache?.Invalidate(accountId);
        commerceProfileCache?.Invalidate(accountId);
        await SaveAsync(AccountKey(accountId), untilUtc, cancellationToken);
    }

    /// <summary>Forgets up to <paramref name="batchSize" /> ended sessions whose cookies have all expired.</summary>
    public async Task<int> CleanupExpiredAsync(
        int batchSize = DefaultCleanupBatchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        // By now even a copied cookie has expired, so there is nothing left to refuse.
        DateTimeOffset expired = timeProvider.GetUtcNow() - SessionLifetime - TimeSpan.FromDays(1);
        List<string> expiredKeys = await db.EndedSessions
            .Where(ended => ended.EndedAtUtc < expired)
            .OrderBy(ended => ended.EndedAtUtc)
            .Select(ended => ended.Key)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (expiredKeys.Count == 0)
            return 0;

        return await db.EndedSessions
            .Where(ended => expiredKeys.Contains(ended.Key) && ended.EndedAtUtc < expired)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static bool TryGetSessionClaims(
        ClaimsPrincipal user,
        out string session,
        out string account,
        out DateTimeOffset signedInAtUtc)
    {
        if (user.FindFirstValue("sid") is not { } sessionId ||
            user.FindFirstValue("sub") is not { } accountId ||
            SignedInAt(user) is not { } signedInAt)
        {
            session = "";
            account = "";
            signedInAtUtc = default;
            return false;
        }

        session = SessionKey(sessionId);
        account = AccountKey(accountId);
        signedInAtUtc = signedInAt;
        return true;
    }

    private CacheLookupResult CheckCache(string session, string account, DateTimeOffset signedInAtUtc)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        bool hasSession = TryGetCached(session, now, out DateTimeOffset? sessionEndedAtUtc);
        if (sessionEndedAtUtc >= signedInAtUtc)
            return CacheLookupResult.Ended;

        bool hasAccount = TryGetCached(account, now, out DateTimeOffset? accountEndedAtUtc);
        if (accountEndedAtUtc >= signedInAtUtc)
            return CacheLookupResult.Ended;

        if (hasSession && hasAccount)
            return CacheLookupResult.Active;

        return new(HasEnded: null, hasSession, sessionEndedAtUtc, hasAccount, accountEndedAtUtc);
    }

    private async Task<bool> LoadAndCacheMissingAsync(
        string session,
        string account,
        DateTimeOffset signedInAtUtc,
        CacheLookupResult cached,
        CancellationToken cancellationToken)
    {
        long generation = Volatile.Read(ref _generation);
        List<EndedSession> rows = await QueryMissingEndedSessionsAsync(
            session, account, cached.HasSession, cached.HasAccount, cancellationToken);

        DateTimeOffset expiresAtUtc = timeProvider.GetUtcNow().Add(CacheDuration);
        DateTimeOffset? sessionEndedAtUtc = cached.HasSession
            ? cached.SessionEndedAtUtc
            : CacheEndedAt(generation, rows, session, expiresAtUtc);
        DateTimeOffset? accountEndedAtUtc = cached.HasAccount
            ? cached.AccountEndedAtUtc
            : CacheEndedAt(generation, rows, account, expiresAtUtc);

        return sessionEndedAtUtc >= signedInAtUtc || accountEndedAtUtc >= signedInAtUtc;
    }

    private Task<List<EndedSession>> QueryMissingEndedSessionsAsync(
        string session,
        string account,
        bool hasSession,
        bool hasAccount,
        CancellationToken cancellationToken)
    {
        IQueryable<EndedSession> query = db.EndedSessions.AsNoTracking();

        if (!hasSession && !hasAccount)
            return query.Where(ended => ended.Key == session || ended.Key == account).ToListAsync(cancellationToken);

        if (!hasSession)
            return query.Where(ended => ended.Key == session).ToListAsync(cancellationToken);

        return query.Where(ended => ended.Key == account).ToListAsync(cancellationToken);
    }

    private DateTimeOffset? CacheEndedAt(
        long generation,
        List<EndedSession> rows,
        string key,
        DateTimeOffset expiresAtUtc)
    {
        DateTimeOffset? endedAtUtc = FindEndedAt(rows, key);
        SetCached(generation, key, endedAtUtc, expiresAtUtc);
        return endedAtUtc;
    }

    private static DateTimeOffset? SignedInAt(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirstValue("auth_time"), CultureInfo.InvariantCulture, out long seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private static string SessionKey(string sessionId) => $"session:{sessionId}";

    private static string AccountKey(string accountId) => $"account:{accountId}";

    private static string CacheKey(string key) => $"{CacheKeyPrefix}{key}";

    private static DateTimeOffset? FindEndedAt(List<EndedSession> rows, string key)
    {
        foreach (EndedSession row in rows)
            if (string.Equals(row.Key, key, StringComparison.Ordinal))
                return row.EndedAtUtc;

        return null;
    }

    private bool TryGetCached(string key, DateTimeOffset now, out DateTimeOffset? endedAtUtc)
    {
        if (memoryCache.TryGetValue(CacheKey(key), out CachedEndedSession? cached) &&
            cached is not null &&
            cached.ExpiresAtUtc > now)
        {
            endedAtUtc = cached.EndedAtUtc;
            return true;
        }

        endedAtUtc = null;
        return false;
    }

    private void SetCached(long generation, string key, DateTimeOffset? endedAtUtc, DateTimeOffset expiresAtUtc)
    {
        lock (CacheLock)
        {
            if (generation == _generation)
                memoryCache.Set(CacheKey(key), new CachedEndedSession(endedAtUtc, expiresAtUtc), CacheDuration);
        }
    }

    private readonly record struct CacheLookupResult(
        bool? HasEnded,
        bool HasSession,
        DateTimeOffset? SessionEndedAtUtc,
        bool HasAccount,
        DateTimeOffset? AccountEndedAtUtc)
    {
        public static readonly CacheLookupResult Ended = new(true, false, null, false, null);
        public static readonly CacheLookupResult Active = new(false, true, null, true, null);
    }

    private sealed record CachedEndedSession(DateTimeOffset? EndedAtUtc, DateTimeOffset ExpiresAtUtc);

    private async Task SaveAsync(string key, DateTimeOffset endedAtUtc, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync(
            $"""
             MERGE [website].[EndedSessions] WITH (HOLDLOCK) AS target
             USING (VALUES ({key}, {endedAtUtc})) AS source ([Key], [EndedAtUtc])
             ON target.[Key] = source.[Key]
             WHEN MATCHED AND target.[EndedAtUtc] < source.[EndedAtUtc] THEN
                 UPDATE SET target.[EndedAtUtc] = source.[EndedAtUtc]
             WHEN NOT MATCHED THEN
                 INSERT ([Key], [EndedAtUtc])
                 VALUES (source.[Key], source.[EndedAtUtc]);
             """,
            cancellationToken);

        lock (CacheLock)
        {
            Interlocked.Increment(ref _generation);
            memoryCache.Remove(CacheKey(key));
        }
    }
}
