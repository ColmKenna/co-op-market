using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Reads a member's own standing (active suspension and active pause) in a single database round-trip.</summary>
internal sealed class MemberStandingReader(MembersDbContext db, IOptions<SuspensionOptions> options)
{
    public async Task<OwnSuspensionResponse> FindOwnAsync(string? accountId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(accountId))
            return new OwnSuspensionResponse(null, null);

        IQueryable<Suspension> runningSuspensions = db.Suspensions.Running();
        IQueryable<Departure> activePauses = db.Departures.ActivePauses();

        var standing = await db.Members.AsNoTracking()
            .Where(member => member.AccountId == accountId)
            .Select(member => new
            {
                Suspension = runningSuspensions
                    .Where(suspension => suspension.MemberId == member.Id
                                         && !db.Departures.Any(departure =>
                                             departure.MemberId == member.Id && departure.ConfirmedAtUtc != null))
                    .Select(suspension => new { suspension.Reason, suspension.StartedAtUtc })
                    .FirstOrDefault(),
                Pause = activePauses
                    .Where(departure => departure.AccountId == member.AccountId)
                    .Select(departure => new { departure.StartedAtUtc, departure.DeleteAtUtc })
                    .FirstOrDefault()
            })
            .SingleOrDefaultAsync(cancellationToken);

        SuspensionNotice? current = standing?.Suspension is { } running
            ? new SuspensionNotice(running.Reason, running.StartedAtUtc, options.Value.ContactEmail)
            : null;
        PauseNotice? paused = standing?.Pause is { DeleteAtUtc: { } deleteAtUtc } pause
            ? new PauseNotice(pause.StartedAtUtc, deleteAtUtc)
            : null;
        return new OwnSuspensionResponse(current, paused);
    }
}
