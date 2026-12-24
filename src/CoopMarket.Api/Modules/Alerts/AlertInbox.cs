using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>Every member's alerts.</summary>
internal sealed class AlertInbox(AlertsDbContext db, IMemberDirectory members)
{
    public const int PageSize = 20;

    private const int DuplicatePrimaryKey = 2627;

    /// <summary>Stores an alert. Unless it is only a message or a suspension, it settles earlier urgent ones about the same thing. Safe to repeat.</summary>
    public async Task ReceiveAsync(OutgoingAlert message, CancellationToken cancellationToken)
    {
        // Neither a message about an overdue item nor a suspension brings it back.
        if (message.Kind is not (AlertKind.MessageReceived or AlertKind.MemberSuspended))
            await db.Alerts
                .Where(alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.IsUrgent &&
                                alert.CreatedAtUtc < message.CreatedAtUtc)
                .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsUrgent, false), cancellationToken);
        // Nobody reads the alerts of a member who left.
        if (message.Kind is not { } kind || await members.FindAsync(message.MemberId, cancellationToken) is null)
            return;

        // A lively conversation makes one alert, not one for every message.
        if (kind == AlertKind.MessageReceived && await db.Alerts.AnyAsync(
                alert => alert.MemberId == message.MemberId && alert.SubjectId == message.SubjectId && alert.Kind == kind &&
                         !alert.IsSeen,
                cancellationToken))
            return;

        var alert = new Alert
        {
            Id = message.AlertId,
            MemberId = message.MemberId,
            Kind = kind,
            SubjectId = message.SubjectId,
            Title = message.Title,
            ActorId = message.ActorId,
            CreatedAtUtc = message.CreatedAtUtc,
            IsUrgent = kind is AlertKind.RequestExpiring or AlertKind.LoanDueSoon or AlertKind.BorrowedOverdue
                or AlertKind.LentOverdue
        };
        db.Alerts.Add(alert);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
        {
            // Delivered before.
        }
        finally
        {
            db.Entry(alert).State = EntityState.Detached;
        }
    }

    /// <summary>Deletes every alert of a member who left. Safe to repeat.</summary>
    public Task EraseAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Alerts.Where(alert => alert.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Everything that is still urgent, newest first.</summary>
    public Task<List<Alert>> FindUrgentAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId && alert.IsUrgent)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id).ToListAsync(cancellationToken);

    /// <summary>One page of the other alerts, newest first.</summary>
    /// <param name="memberId">Whose alerts.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public async Task<(IReadOnlyList<Alert> Alerts, bool HasMore)> FindAsync(
        Guid memberId, int page, CancellationToken cancellationToken)
    {
        List<Alert> found = await db.Alerts.AsNoTracking().Where(alert => alert.MemberId == memberId && !alert.IsUrgent)
            .OrderByDescending(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    public Task<int> CountUnseenAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Alerts.CountAsync(alert => alert.MemberId == memberId && !alert.IsSeen, cancellationToken);

    /// <summary>Marks the member's own alerts as seen. IDs of anyone else's are ignored.</summary>
    public Task MarkSeenAsync(Guid memberId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        db.Alerts.Where(alert => alert.MemberId == memberId && ids.Contains(alert.Id) && !alert.IsSeen)
            .ExecuteUpdateAsync(update => update.SetProperty(alert => alert.IsSeen, true), cancellationToken);
}
