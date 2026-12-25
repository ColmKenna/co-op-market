using CoopMarket.Api.Modules.Moderation.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Which moderators read the conversation about a claim. The claim itself belongs to the Exchanges module.</summary>
internal sealed class ClaimCases(ModerationDbContext db, TimeProvider clock)
{
    /// <summary>Records for good that a moderator opens a conversation. Call it before anything is read.</summary>
    public Task RecordAccessAsync(Guid claimId, Guid conversationId, string accountId, CancellationToken cancellationToken)
    {
        db.ConversationAccesses.Add(new ConversationAccess
        {
            ConversationId = conversationId,
            CaseId = claimId,
            AccountId = accountId,
            AtUtc = clock.GetUtcNow()
        });
        return db.SaveChangesAsync(cancellationToken);
    }

    /// <returns>Who opened it because of the claim, oldest first.</returns>
    public Task<List<ConversationAccess>> FindAccessesAsync(Guid claimId, Guid conversationId, CancellationToken cancellationToken) =>
        db.ConversationAccesses.AsNoTracking()
            .Where(access => access.ConversationId == conversationId && access.CaseId == claimId)
            .OrderBy(access => access.Id).ToListAsync(cancellationToken);
}
