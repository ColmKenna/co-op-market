using CoopMarket.Api.Modules.Members.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

internal sealed class MemberProfiles(MembersDbContext db, TimeProvider timeProvider)
{
    private const int DuplicateIndexKey = 2601;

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

    private Task<Member?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.AccountId == accountId, cancellationToken);
}
