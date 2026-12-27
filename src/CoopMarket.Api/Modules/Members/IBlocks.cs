namespace CoopMarket.Api.Modules.Members;

/// <summary>What other modules may ask about blocks. Never tell a member that someone blocked them.</summary>
internal interface IBlocks
{
    /// <returns>Everyone whom the member can't start anything with, whichever of the two blocked the other.</returns>
    Task<HashSet<Guid>> FindForAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>The same for the member behind an account, if it has a profile.</summary>
    Task<HashSet<Guid>> FindForAccountAsync(string accountId, CancellationToken cancellationToken);

    /// <summary>Whether either member has blocked the other.</summary>
    Task<bool> AreBlockedAsync(Guid firstMemberId, Guid secondMemberId, CancellationToken cancellationToken);
}
