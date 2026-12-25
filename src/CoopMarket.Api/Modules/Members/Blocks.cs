using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Who blocked whom.</summary>
internal sealed class Blocks(MembersDbContext db, IMemberExchanges exchanges, TimeProvider clock) : IBlocks
{
    public Task<HashSet<Guid>> FindForAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Blocks.Where(block => block.BlockerId == memberId || block.BlockedId == memberId)
            .Select(block => block.BlockerId == memberId ? block.BlockedId : block.BlockerId)
            .ToHashSetAsync(cancellationToken);

    public Task<HashSet<Guid>> FindForAccountAsync(string accountId, CancellationToken cancellationToken) =>
        (from member in db.Members
            where member.AccountId == accountId
            from block in db.Blocks
            where block.BlockerId == member.Id || block.BlockedId == member.Id
            select block.BlockerId == member.Id ? block.BlockedId : block.BlockerId).ToHashSetAsync(cancellationToken);

    /// <summary>Whether the first member blocked the second.</summary>
    public Task<bool> ExistsAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken) =>
        db.Blocks.AnyAsync(block => block.BlockerId == blockerId && block.BlockedId == blockedId, cancellationToken);

    /// <returns>Everyone the member blocked, by name. Members who are leaving are left out.</returns>
    public Task<List<BlockResponse>> FindOwnAsync(Guid blockerId, CancellationToken cancellationToken) =>
        (from block in db.Blocks
            join blocked in db.Members on block.BlockedId equals blocked.Id
            where block.BlockerId == blockerId &&
                  !db.Departures.Any(departure => departure.MemberId == blocked.Id && departure.ConfirmedAtUtc != null)
            orderby blocked.DisplayName, blocked.Id
            select new BlockResponse(blocked.Id, blocked.DisplayName, block.CreatedAtUtc)).ToListAsync(cancellationToken);

    /// <summary>
    ///     Blocks a member, closes the requests between the two that nobody accepted yet, and withdraws the blocker's own
    ///     vouch. Whatever they already arrange carries on. Safe to repeat.
    /// </summary>
    public async Task BlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(blockerId, blockedId, cancellationToken))
        {
            db.Blocks.Add(new Block { BlockerId = blockerId, BlockedId = blockedId, CreatedAtUtc = clock.GetUtcNow() });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
            {
                // The same form was sent twice.
                db.ChangeTracker.Clear();
            }
        }

        await db.Vouches.Where(vouch => vouch.AuthorId == blockerId && vouch.SubjectId == blockedId)
            .ExecuteDeleteAsync(cancellationToken);
        await exchanges.CloseForBlockAsync(blockerId, blockedId, cancellationToken);
    }

    /// <summary>Safe to repeat.</summary>
    public Task UnblockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken) =>
        db.Blocks.Where(block => block.BlockerId == blockerId && block.BlockedId == blockedId).ExecuteDeleteAsync(cancellationToken);
}

/// <param name="MemberId">Whom they blocked.</param>
/// <param name="MemberName">That member's name.</param>
/// <param name="CreatedAtUtc">Since when.</param>
internal sealed record BlockResponse(Guid MemberId, string MemberName, DateTimeOffset CreatedAtUtc);
