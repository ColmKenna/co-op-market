using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Moderation.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Someone who was reported learns of it only when a moderator acts, and never who did it.</summary>
internal sealed class ModerationData(ModerationDbContext db, IMemberDirectory members) : IMemberDataSource
{
    public async Task<IReadOnlyList<ExportSection>> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        var sent = await db.Reports.AsNoTracking().Where(report => report.ReporterId == member.Id)
            .Join(db.Cases, report => report.CaseId, moderated => moderated.Id, (report, moderated) => new
            {
                Report = report, moderated.SubjectType, moderated.Title, moderated.MemberId, moderated.Outcome, moderated.ClosedAtUtc
            })
            .OrderBy(found => found.Report.ReportedAtUtc).ToListAsync(cancellationToken);
        List<ModerationCase> decisions = await db.Cases.AsNoTracking()
            .Where(moderated => moderated.MemberId == member.Id && moderated.Outcome != null)
            .OrderBy(moderated => moderated.ClosedAtUtc).ToListAsync(cancellationToken);
        ExportedNames names = await members.FindExportedNamesAsync(member, sent.Select(found => found.MemberId), cancellationToken);

        return
        [
            new ExportSection("reportsSent", "Reports you sent", sent.Select(found => new
            {
                What = found.SubjectType, About = found.Title, Member = names[found.MemberId], found.Report.Reason, found.Report.Details,
                SentAt = found.Report.ReportedAtUtc, Result = ReportEndpoints.MapProgress(found.Outcome, isAboutYou: false),
                DecidedAt = found.ClosedAtUtc
            }).ToArray()),
            new ExportSection("decisionsAboutYou", "What moderators decided about you", decisions
                .Where(moderated => moderated.IsKnownToMember)
                .Select(moderated => new
                {
                    What = moderated.SubjectType, About = moderated.Title,
                    Result = ReportEndpoints.MapProgress(moderated.Outcome, isAboutYou: true), moderated.Note,
                    DecidedAt = moderated.ClosedAtUtc
                }).ToArray())
        ];
    }
}
