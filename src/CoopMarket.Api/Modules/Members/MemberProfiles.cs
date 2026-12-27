using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

internal sealed class MemberProfiles(MembersDbContext db, TimeProvider timeProvider) : IMemberDirectory
{
    Task<MemberSummary?> IMemberDirectory.FindAsync(Guid id, CancellationToken cancellationToken) =>
        SummariseAsync(Present().Where(member => member.Id == id), cancellationToken);

    Task<Dictionary<Guid, string>> IMemberDirectory.FindNamesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : Present().AsNoTracking()
                .Where(member => ids.Contains(member.Id))
                .Select(member => new { member.Id, member.DisplayName })
                .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);

    Task<Dictionary<Guid, string>> IMemberDirectory.FindAccountIdsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : Present().AsNoTracking()
                .Where(member => ids.Contains(member.Id))
                .Select(member => new { member.Id, member.AccountId })
                .ToDictionaryAsync(member => member.Id, member => member.AccountId, cancellationToken);

    Task<MemberSummary?> IMemberDirectory.FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        SummariseAsync(Present().Where(member => member.AccountId == accountId), cancellationToken);

    /// <summary>
    ///     Whether to ask the member for their location. The answer is yes only once, and never when they have one or
    ///     can't set one because they are suspended.
    /// </summary>
    public async Task<bool> TakeAreaPromptAsync(string accountId, CancellationToken cancellationToken) =>
        await db.Members.Where(member => member.AccountId == accountId && !member.WasAskedForArea && member.Area == null &&
                                         !db.Suspensions.Any(suspension => suspension.MemberId == member.Id && suspension.EndedAtUtc == null))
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
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            // Another request for this account created the profile first.
            db.ChangeTracker.Clear();
            return (await FindByAccountAsync(accountId, cancellationToken))!;
        }
    }

    /// <summary>Whether an account is being deleted, or was a moment ago. It can't change anything then.</summary>
    public Task<bool> IsLeavingAsync(string accountId, CancellationToken cancellationToken) =>
        db.Departures.AnyAsync(departure => departure.AccountId == accountId, cancellationToken);

    /// <summary>Everyone but the members who are leaving. To the other modules, those are gone already.</summary>
    private IQueryable<Member> Present() => db.Members.Where(
        member => !db.Departures.Any(departure => departure.MemberId == member.Id && departure.ConfirmedAtUtc != null));

    private async Task<MemberSummary?> SummariseAsync(IQueryable<Member> found, CancellationToken cancellationToken) =>
        await found.AsNoTracking()
            .Select(member => new
            {
                Member = member,
                IsSuspended = db.Suspensions.Any(suspension => suspension.MemberId == member.Id && suspension.EndedAtUtc == null)
            })
            .SingleOrDefaultAsync(cancellationToken) is { Member: var member, IsSuspended: var isSuspended }
            ? new MemberSummary(member.Id, member.DisplayName, member.Area, isSuspended)
            : null;

    private Task<Member?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.AccountId == accountId, cancellationToken);
}
