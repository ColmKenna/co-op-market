namespace CoopMarket.Api.Modules.Members;

/// <summary>What other modules may ask about blocks. Never tell a member that someone blocked them.</summary>
internal interface IBlocks
{
    /// <returns>Everyone whom the member can't start anything with, whichever of the two blocked the other.</returns>
    Task<HashSet<Guid>> FindForAsync(Guid memberId, CancellationToken cancellationToken);
}
