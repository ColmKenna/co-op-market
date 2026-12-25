using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

internal sealed class AlertsData(AlertsDbContext db, IMemberDirectory members) : IMemberDataSource
{
    public async Task<IReadOnlyList<ExportSection>> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        List<Alert> alerts = await db.Alerts.AsNoTracking().Where(alert => alert.MemberId == member.Id)
            .OrderBy(alert => alert.CreatedAtUtc).ThenBy(alert => alert.Id).ToListAsync(cancellationToken);
        ExportedNames names = await members.FindExportedNamesAsync(
            member, alerts.Select(alert => alert.ActorId).OfType<Guid>(), cancellationToken);

        return
        [
            new ExportSection("alerts", "Your alerts", alerts.Select(alert => new
            {
                What = alert.Kind, About = alert.Title, Member = alert.ActorId is { } actor ? names[actor] : null, At = alert.CreatedAtUtc,
                alert.IsSeen
            }).ToArray())
        ];
    }
}
