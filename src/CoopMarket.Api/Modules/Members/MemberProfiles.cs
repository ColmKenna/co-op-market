using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

internal sealed class MemberProfiles(MembersDbContext db, TimeProvider timeProvider) : IMemberDirectory
{
    private const int DuplicateIndexKey = 2601;

    async Task<MemberSummary?> IMemberDirectory.FindAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) is { } member ? Summarise(member) : null;

    Task<Dictionary<Guid, string>> IMemberDirectory.FindNamesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        db.Members.Where(member => ids.Contains(member.Id))
            .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);

    async Task<MemberSummary?> IMemberDirectory.FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        await FindByAccountAsync(accountId, cancellationToken) is { } member ? Summarise(member) : null;

    /// <summary>Whether to ask the member for their location. The answer is yes only once, and never when they have one.</summary>
    public async Task<bool> TakeAreaPromptAsync(string accountId, CancellationToken cancellationToken) =>
        await db.Members.Where(member => member.AccountId == accountId && !member.WasAskedForArea && member.Area == null)
            .ExecuteUpdateAsync(update => update.SetProperty(member => member.WasAskedForArea, true), cancellationToken) == 1;

    /// <summary>Moves a member. A check of their old address then says so.</summary>
    /// <returns>The changed profile, or null when the account has none.</returns>
    public async Task<Member?> SetAreaAsync(string accountId, Area area, CancellationToken cancellationToken)
    {
        while (true)
        {
            Member? member = await db.Members.SingleOrDefaultAsync(member => member.AccountId == accountId, cancellationToken);
            if (member is null)
                return null;

            if (member.Area?.Name != area.Name)
                foreach (Verification old in await db.Verifications
                             .Where(old => old.MemberId == member.Id && old.Kind == VerificationKind.Address && !old.HasMoved)
                             .ToListAsync(cancellationToken))
                    old.HasMoved = true;
            member.Area = area;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return member;
            }
            catch (DbUpdateConcurrencyException)
            {
                // An administrator decided on the address at the same moment.
                db.ChangeTracker.Clear();
            }
        }
    }

    public Task<Member?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.Id == id, cancellationToken);

    /// <summary>Returns the account's profile, creating it the first time. An existing profile doesn't change.</summary>
    public async Task<Member> GetOrCreateAsync(string accountId, string displayName, CancellationToken cancellationToken)
    {
        if (await FindByAccountAsync(accountId, cancellationToken) is { } existing)
            return existing;

        var member = new Member
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            DisplayName = displayName,
            JoinedAtUtc = timeProvider.GetUtcNow()
        };
        db.Members.Add(member);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return member;
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicateIndexKey })
        {
            // Another request for this account created the profile first.
            db.ChangeTracker.Clear();
            return (await FindByAccountAsync(accountId, cancellationToken))!;
        }
    }

    private static MemberSummary Summarise(Member member) => new(member.Id, member.DisplayName, member.Area);

    private Task<Member?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.AccountId == accountId, cancellationToken);
}
