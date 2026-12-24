using System.Globalization;
using System.Security.Claims;
using CoopMarket.Web.Sessions.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Web.Sessions;

/// <summary>
///     Remembers which sessions have ended. The session itself is in the browser's cookie, so without this a
///     copy of the cookie would keep working.
/// </summary>
internal sealed class EndedSessions(SessionsDbContext db, TimeProvider timeProvider)
{
    /// <summary>How long a session lasts after the last visit, if the member asked to be remembered.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    private const int DuplicatePrimaryKey = 2627;

    /// <summary>Checks a signed-in person's session. One without the usual claims can't be checked, so it has ended.</summary>
    public async Task<bool> HasEndedAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (user.FindFirstValue("sid") is not { } sessionId ||
            user.FindFirstValue("sub") is not { } accountId ||
            !long.TryParse(user.FindFirstValue("auth_time"), CultureInfo.InvariantCulture, out long signedInAt))
            return true;

        string session = SessionKey(sessionId);
        string account = AccountKey(accountId);
        DateTimeOffset signedInAtUtc = DateTimeOffset.FromUnixTimeSeconds(signedInAt);
        return await db.EndedSessions.AnyAsync(
            ended => ended.Key == session || (ended.Key == account && ended.EndedAtUtc >= signedInAtUtc),
            cancellationToken);
    }

    public Task EndAsync(string sessionId, CancellationToken cancellationToken) =>
        SaveAsync(SessionKey(sessionId), timeProvider.GetUtcNow(), cancellationToken);

    /// <summary>Ends every session of an account that began by a moment. Later ones carry on.</summary>
    public Task EndAllAsync(string accountId, DateTimeOffset untilUtc, CancellationToken cancellationToken) =>
        SaveAsync(AccountKey(accountId), untilUtc, cancellationToken);

    private static string SessionKey(string sessionId) => $"session:{sessionId}";

    private static string AccountKey(string accountId) => $"account:{accountId}";

    private async Task SaveAsync(string key, DateTimeOffset endedAtUtc, CancellationToken cancellationToken)
    {
        // By now even a copied cookie has expired, so there is nothing left to refuse.
        DateTimeOffset expired = timeProvider.GetUtcNow() - SessionLifetime - TimeSpan.FromDays(1);
        await db.EndedSessions.Where(ended => ended.EndedAtUtc < expired).ExecuteDeleteAsync(cancellationToken);

        if (await db.EndedSessions.AnyAsync(ended => ended.Key == key, cancellationToken))
        {
            await MoveForwardAsync(key, endedAtUtc, cancellationToken);
            return;
        }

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

    private Task MoveForwardAsync(string key, DateTimeOffset endedAtUtc, CancellationToken cancellationToken) =>
        db.EndedSessions
            .Where(ended => ended.Key == key && ended.EndedAtUtc < endedAtUtc)
            .ExecuteUpdateAsync(update => update.SetProperty(ended => ended.EndedAtUtc, endedAtUtc), cancellationToken);
}
