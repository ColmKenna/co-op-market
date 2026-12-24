using System.Globalization;
using System.Security.Claims;
using CoopMarket.Web.Sessions.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CoopMarket.Web.Sessions;

/// <summary>
///     Remembers which sessions have ended. The session itself is in the browser's cookie, so without this a
///     copy of the cookie would keep working.
/// </summary>
internal sealed class EndedSessions(SessionsDbContext db, IMemoryCache memoryCache, TimeProvider timeProvider)
{
    /// <summary>How long a session lasts after the last visit, if the member asked to be remembered.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    /// <summary>How long ended-session lookups stay cached in memory before re-checking SQL Server.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

    private const int DuplicatePrimaryKey = 2627;
    private const string CacheKeyPrefix = "EndedSession:";

    /// <summary>
    ///     Checks a signed-in person's session. One without the usual claims can't be checked, so it has ended.
    ///     The time matters for a single session too, because the sign-in server keeps a session's ID when the
    ///     same person enters their password again.
    /// </summary>
    public async Task<bool> HasEndedAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sid") is not { } sessionId ||
            user.FindFirstValue("sub") is not { } accountId ||
            SignedInAt(user) is not { } signedInAtUtc)
            return true;

        string session = SessionKey(sessionId);
        string account = AccountKey(accountId);
        DateTimeOffset now = timeProvider.GetUtcNow();

        bool hasSession = TryGetCached(session, now, out DateTimeOffset? sessionEndedAtUtc);
        if (hasSession && sessionEndedAtUtc >= signedInAtUtc)
            return true;

        bool hasAccount = TryGetCached(account, now, out DateTimeOffset? accountEndedAtUtc);
        if (hasAccount && accountEndedAtUtc >= signedInAtUtc)
            return true;

        if (hasSession && hasAccount)
            return false;

        List<EndedSession> rows = (!hasSession, !hasAccount) switch
        {
            (true, true) => await db.EndedSessions.AsNoTracking()
                .Where(ended => ended.Key == session || ended.Key == account)
                .ToListAsync(cancellationToken),
            (true, false) => await db.EndedSessions.AsNoTracking()
                .Where(ended => ended.Key == session)
                .ToListAsync(cancellationToken),
            (false, true) => await db.EndedSessions.AsNoTracking()
                .Where(ended => ended.Key == account)
                .ToListAsync(cancellationToken),
            _ => []
        };

        DateTimeOffset expiresAtUtc = timeProvider.GetUtcNow().Add(CacheDuration);
        if (!hasSession)
        {
            sessionEndedAtUtc = FindEndedAt(rows, session);
            SetCached(session, sessionEndedAtUtc, expiresAtUtc);
        }

        if (!hasAccount)
        {
            accountEndedAtUtc = FindEndedAt(rows, account);
            SetCached(account, accountEndedAtUtc, expiresAtUtc);
        }

        return sessionEndedAtUtc >= signedInAtUtc || accountEndedAtUtc >= signedInAtUtc;
    }

    /// <summary>Ends the session that a signed-in person is using.</summary>
    public async Task EndAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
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
    public Task EndAllAsync(string accountId, DateTimeOffset untilUtc, CancellationToken cancellationToken) =>
        SaveAsync(AccountKey(accountId), untilUtc, cancellationToken);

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

    private void SetCached(string key, DateTimeOffset? endedAtUtc, DateTimeOffset expiresAtUtc) =>
        memoryCache.Set(
            CacheKey(key),
            new CachedEndedSession(endedAtUtc, expiresAtUtc),
            new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheDuration });

    private async Task SaveAsync(string key, DateTimeOffset endedAtUtc, CancellationToken cancellationToken)
    {
        // By now even a copied cookie has expired, so there is nothing left to refuse.
        DateTimeOffset expired = timeProvider.GetUtcNow() - SessionLifetime - TimeSpan.FromDays(1);
        await db.EndedSessions.Where(ended => ended.EndedAtUtc < expired).ExecuteDeleteAsync(cancellationToken);

        if (await db.EndedSessions.AnyAsync(ended => ended.Key == key, cancellationToken))
            await MoveForwardAsync(key, endedAtUtc, cancellationToken);
        else
        {
            db.EndedSessions.Add(new EndedSession { Key = key, EndedAtUtc = endedAtUtc });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
            {
                // Another request saved it first.
                db.ChangeTracker.Clear();
                await MoveForwardAsync(key, endedAtUtc, cancellationToken);
            }
        }

        memoryCache.Remove(CacheKey(key));
    }

    private Task MoveForwardAsync(string key, DateTimeOffset endedAtUtc, CancellationToken cancellationToken) =>
        db.EndedSessions
            .Where(ended => ended.Key == key && ended.EndedAtUtc < endedAtUtc)
            .ExecuteUpdateAsync(update => update.SetProperty(ended => ended.EndedAtUtc, endedAtUtc), cancellationToken);

    private sealed record CachedEndedSession(DateTimeOffset? EndedAtUtc, DateTimeOffset ExpiresAtUtc);
}
