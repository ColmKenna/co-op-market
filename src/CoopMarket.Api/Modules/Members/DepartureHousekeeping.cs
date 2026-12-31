using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Scheduled departure maintenance: warning emails, interrupted confirmations, due erasures, and retention cleanup.</summary>
internal sealed class DepartureHousekeeping(
    MembersDbContext db,
    DepartureConfirmation confirmation,
    DepartureWarningSender warnings,
    MemberEraser eraser,
    TimeProvider clock,
    ILogger<DepartureHousekeeping> logger)
{
    /// <summary>
    ///     How long to wait before anything is deleted. Whatever was sent at the same moment has arrived by then, and the
    ///     member has been signed out.
    /// </summary>
    private static readonly TimeSpan WaitsFor = TimeSpan.FromMinutes(1);

    /// <summary>After this long, someone has to look into it.</summary>
    private static readonly TimeSpan LateAfter = TimeSpan.FromDays(1);

    /// <summary>How long a finished one is kept, so that an access token from before can't create a new profile.</summary>
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

    /// <summary>Sends 14-day warnings, deletes what is due, and forgets what finished a day ago. Failures are logged so the next run tries again.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset started = now - WaitsFor;

        await PurgeFinishedAsync(now - KeptFor, cancellationToken);
        await SendDueWarningsAsync(now, now + Departures.WarningLeadTime, cancellationToken);
        await ConfirmInterruptedAsync(now, started, cancellationToken);
        await EraseDueAsync(now, started, cancellationToken);
    }

    private Task PurgeFinishedAsync(DateTimeOffset finishedBefore, CancellationToken cancellationToken) =>
        db.Departures.Where(departure => departure.FinishedAtUtc < finishedBefore)
            .ExecuteDeleteAsync(cancellationToken);

    private async Task SendDueWarningsAsync(
        DateTimeOffset now, DateTimeOffset warningCutoff, CancellationToken cancellationToken)
    {
        if (!warnings.IsConfigured)
            return;

        List<Departure> dueWarnings = await db.Departures.AsNoTracking()
            .ActivePauses()
            .Where(departure => departure.WarningSentAtUtc == null
                                && (departure.NextWarningAtUtc == null || departure.NextWarningAtUtc <= now)
                                && departure.DeleteAtUtc <= warningCutoff
                                && departure.DeleteAtUtc > now)
            .ToListAsync(cancellationToken);
        if (dueWarnings.Count > 0)
            await warnings.SendWarningsAsync(dueWarnings, cancellationToken);
    }

    private async Task ConfirmInterruptedAsync(
        DateTimeOffset now, DateTimeOffset startedBefore, CancellationToken cancellationToken)
    {
        // Finish interrupted unconfirmed departures (both pauses and immediate deletions).
        List<Departure> unconfirmed = await db.Departures.AsNoTracking()
            .Unconfirmed()
            .Where(departure => departure.StartedAtUtc <= startedBefore)
            .ToListAsync(cancellationToken);
        foreach (Departure departure in unconfirmed)
            try
            {
                if (await confirmation.ConfirmAsync(departure, cancellationToken) && departure.DeleteAtUtc is null)
                    await eraser.EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                logger.Log(
                    now - departure.StartedAtUtc > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be confirmed since {StartedAtUtc}", departure.AccountId, departure.StartedAtUtc);
            }
    }

    private async Task EraseDueAsync(
        DateTimeOffset now, DateTimeOffset startedBefore, CancellationToken cancellationToken)
    {
        // Erase confirmed departures whose due time has arrived.
        List<Departure> due = await db.Departures.AsNoTracking()
            .Where(departure => departure.FinishedAtUtc == null
                                && departure.ConfirmedAtUtc != null
                                && ((departure.DeleteAtUtc == null && departure.StartedAtUtc <= startedBefore)
                                    || (departure.DeleteAtUtc != null && departure.DeleteAtUtc <= now)))
            .ToListAsync(cancellationToken);
        foreach (Departure departure in due)
            try
            {
                await eraser.EraseAsync(departure, cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                DateTimeOffset dueAt = departure.DeleteAtUtc ?? departure.StartedAtUtc;
                logger.Log(
                    now - dueAt > LateAfter ? LogLevel.Error : LogLevel.Warning, error,
                    "Account {AccountId} is waiting to be deleted since {DueAtUtc}", departure.AccountId, dueAt);
            }
    }
}
