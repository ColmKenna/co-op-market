using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Pagination;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Every member's alerts.</summary>
internal sealed class AlertInbox(
    AlertsDbContext db, IMemberDirectory members, IApiEmailSender emailSender, AlertBatchDelivery batchDelivery)
{
    public const int PageSize = 20;

    /// <summary>Stores an alert. Unless something else still has to happen, it settles earlier urgent ones about the same thing. Safe to repeat.</summary>
    public Task ReceiveAsync(OutgoingAlert message, CancellationToken cancellationToken) =>
        ReceiveOneAsync(message, cancellationToken);

    /// <summary>
    ///     Stores a batch of alerts in order, settling earlier urgent ones, suppressing duplicate unseen message alerts,
    ///     and ignoring duplicate alert IDs. Safe to repeat.
    /// </summary>
    public Task ReceiveAsync(IReadOnlyList<OutgoingAlert> messages, CancellationToken cancellationToken) =>
        batchDelivery.ReceiveBatchAsync(messages, ReceiveOneAsync, cancellationToken);

    private async Task ReceiveOneAsync(OutgoingAlert message, CancellationToken cancellationToken)
    {
        await SettleEarlierUrgentAsync(message, cancellationToken);
        // Nobody reads the alerts of a member who left.
        if (message.Kind is not { } kind || await members.FindAsync(message.MemberId, cancellationToken) is null)
            return;

        // A lively conversation makes one alert, not one for every message.
        if (await HasUnseenMessageAlertAsync(message, kind, cancellationToken))
            return;

        await InsertSingleAlertAsync(message, kind, cancellationToken);
    }

    // Neither a message about an overdue item nor a suspension brings it back, and nor does asking for more time.
    private Task SettleEarlierUrgentAsync(OutgoingAlert message, CancellationToken cancellationToken) =>
        SettlesUrgent(message.Kind)
            ? db.Alerts
                .Where(alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.IsUrgent &&
                                alert.CreatedAtUtc < message.CreatedAtUtc)
                .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsUrgent, false), cancellationToken)
            : Task.CompletedTask;

    private Task<bool> HasUnseenMessageAlertAsync(OutgoingAlert message, AlertKind kind, CancellationToken cancellationToken) =>
        kind == AlertKind.MessageReceived
            ? db.Alerts.AnyAsync(
                alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.Kind == kind &&
                         !alert.IsSeen,
                cancellationToken)
            : Task.FromResult(false);

    private async Task InsertSingleAlertAsync(OutgoingAlert message, AlertKind kind, CancellationToken cancellationToken)
    {
        Alert alert = CreateAlert(message, kind);
        QueuedAlertEmail? queued = emailSender.IsConfigured ? CreateQueuedEmail(alert) : null;
        db.Alerts.Add(alert);
        if (queued is not null)
            db.EmailQueue.Add(queued);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // Delivered before.
        }
        finally
        {
            db.Entry(alert).State = EntityState.Detached;
            if (queued is not null)
                db.Entry(queued).State = EntityState.Detached;
        }
    }

    // A claim can wait for its borrower's answer and for an answer to a question at the same time.
    internal static bool SettlesUrgent(AlertKind? kind) =>
        kind is not (AlertKind.MessageReceived or AlertKind.MemberSuspended or AlertKind.ClaimQuestion or AlertKind.ClaimDisputed
            or AlertKind.ClaimChanged or AlertKind.MoreTimeAsked or AlertKind.MoreTimeDeclined);

    internal static Alert CreateAlert(OutgoingAlert message, AlertKind kind) => new()
    {
        Id = message.AlertId,
        MemberId = message.MemberId,
        Kind = kind,
        SubjectId = message.SubjectId,
        Title = message.Title,
        ActorId = message.ActorId,
        CreatedAtUtc = message.CreatedAtUtc,
        IsUrgent = kind is AlertKind.RequestExpiring or AlertKind.LoanDueSoon or AlertKind.BorrowedOverdue
            or AlertKind.LentOverdue or AlertKind.ClaimRaised or AlertKind.ClaimQuestion
    };

    internal static QueuedAlertEmail CreateQueuedEmail(Alert alert) => new()
    {
        Id = Guid.NewGuid(),
        AlertId = alert.Id,
        MemberId = alert.MemberId,
        Kind = alert.Kind,
        SubjectId = alert.SubjectId,
        Title = alert.Title,
        ActorId = alert.ActorId,
        CreatedAtUtc = alert.CreatedAtUtc,
        DueAtUtc = alert.CreatedAtUtc
    };

    /// <summary>Deletes every alert, queued alert email, and email preference of a member who left. Safe to repeat.</summary>
    public async Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.EmailQueue.Where(email => email.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        // Mail for someone else may still be waiting for delivery or a retry.
        await db.EmailQueue.Where(email => email.ActorId == memberId)
            .ExecuteUpdateAsync(set => set.SetProperty(email => email.ActorId, (Guid?)null), cancellationToken);
        await db.EmailPreferences.Where(preference => preference.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Alerts.Where(alert => alert.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Everything that is still urgent, newest first.</summary>
    public Task<List<Alert>> FindUrgentAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId && alert.IsUrgent)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id).ToListAsync(cancellationToken);

    /// <summary>One page of the other alerts, newest first.</summary>
    /// <param name="memberId">Whose alerts.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public Task<(IReadOnlyList<Alert> Alerts, bool HasMore)> FindAsync(
        Guid memberId, int page, CancellationToken cancellationToken) =>
        db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId && !alert.IsUrgent)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id)
            .ToOffsetPageAsync(page, PageSize, cancellationToken);

    /// <summary>The header needs the five newest alerts and a count across the whole inbox.</summary>
    public async Task<(int Count, Alert[] Recent)> GetUnseenSummaryAsync(
        Guid memberId, int limit, CancellationToken token)
    {
        var rows = await db.Alerts.AsNoTracking().Where(a => a.MemberId == memberId)
            .OrderByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id)
            .Take(limit)
            .Select(a => new
            {
                Unseen = db.Alerts.Count(other => other.MemberId == memberId && !other.IsSeen),
                a.Id, a.Kind, a.SubjectId, a.Title, a.ActorId, a.CreatedAtUtc, a.IsSeen
            }).ToArrayAsync(token);
        return (rows.FirstOrDefault()?.Unseen ?? 0, [.. rows.Select(a => new Alert
        {
            MemberId = memberId, Id = a.Id, Kind = a.Kind, SubjectId = a.SubjectId,
            Title = a.Title, ActorId = a.ActorId, CreatedAtUtc = a.CreatedAtUtc, IsSeen = a.IsSeen
        })]);
    }

    /// <summary>Marks the member's own alerts as seen. IDs of anyone else's are ignored.</summary>
    public Task MarkSeenAsync(Guid memberId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        db.Alerts.Where(alert => alert.MemberId == memberId && ids.Contains(alert.Id) && !alert.IsSeen)
            .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsSeen, true), cancellationToken);
}
