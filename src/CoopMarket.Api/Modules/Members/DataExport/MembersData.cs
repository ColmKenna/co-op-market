using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members.DataExport;

internal sealed class MembersData(MembersDbContext db, IAccountDetails accounts, Vouches vouches)
    : IMemberDataSource
{
    public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        Task<AccountDetails> accountTask = accounts.GetAsync(member.AccountId, cancellationToken);
        Member profile = await db.Members.AsNoTracking().SingleAsync(own => own.Id == member.Id, cancellationToken);
        List<Verification> checks = await db.Verifications.AsNoTracking().Where(check => check.MemberId == member.Id)
            .OrderBy(check => check.SentAtUtc).ToListAsync(cancellationToken);
        List<Vouch> given = await db.Vouches.AsNoTracking().Where(vouch => vouch.AuthorId == member.Id)
            .OrderBy(vouch => vouch.CreatedAtUtc).ToListAsync(cancellationToken);
        List<Vouch> received = await vouches.FindAllReceivedAsync(member.Id, cancellationToken);
        List<Block> blocks = await db.Blocks.AsNoTracking().Where(block => block.BlockerId == member.Id)
            .OrderBy(block => block.CreatedAtUtc).ToListAsync(cancellationToken);
        List<Suspension> suspensions = await db.Suspensions.AsNoTracking().Where(suspension => suspension.MemberId == member.Id)
            .OrderBy(suspension => suspension.StartedAtUtc).ToListAsync(cancellationToken);
        AccountDetails account = await accountTask;

        Guid[] memberIds =
        [
            .. given.Select(vouch => vouch.SubjectId),
            .. received.Select(vouch => vouch.AuthorId),
            .. blocks.Select(block => block.BlockedId)
        ];

        return new PendingExportSections(memberIds, names =>
        [
            new ExportSection("account", "Your account", new
            {
                account.FullName,
                EmailAddress = account.Email,
                account.PhoneNumber,
                account.UsesSecondFactor,
                YouAgreedTo = account.Consents.Select(consent => new
                {
                    What = consent.Kind switch
                    {
                        "PrivacyNotice" => "The privacy notice",
                        "AgeOver18" => "That you are over 18",
                        var other => other
                    },
                    Version = consent.NoticeVersion,
                    At = consent.GivenAtUtc
                }).ToArray()
            }),
            new ExportSection("profile", "Your profile", new
            {
                Name = profile.DisplayName, TownOrVillage = profile.Area?.Name, JoinedAt = profile.JoinedAtUtc,
                profile.IsCommunityChampion
            }),
            new ExportSection("verifications", "Checks of who you are and where you live", checks.Select(check => new
            {
                What = check.Kind, TownOrVillage = check.Place, SentAt = check.SentAtUtc, check.Status, DecidedAt = check.DecidedAtUtc,
                check.Reason, YouMovedSince = check.HasMoved
            }).ToArray()),
            new ExportSection("vouchesGiven", "Members you vouch for", given.Select(vouch => new
            {
                Member = names[vouch.SubjectId], Since = vouch.CreatedAtUtc,
                vouch.IsChampion, WithdrawnAt = vouch.WithdrawnAtUtc
            }).ToArray()),
            new ExportSection("vouchesReceived", "Members who vouch for you", received.Select(vouch => new
            {
                Member = names[vouch.AuthorId], Since = vouch.CreatedAtUtc,
                vouch.IsChampion, WithdrawnAt = vouch.WithdrawnAtUtc
            }).ToArray()),
            new ExportSection("blockedMembers", "Members you blocked", blocks.Select(block => new
            {
                Member = names[block.BlockedId], Since = block.CreatedAtUtc
            }).ToArray()),
            // The private note is left out.
            new ExportSection("suspensions", "Times when your account was suspended", suspensions.Select(suspension => new
            {
                From = suspension.StartedAtUtc, Until = suspension.EndedAtUtc, suspension.Reason
            }).ToArray())
        ]);
    }
}
