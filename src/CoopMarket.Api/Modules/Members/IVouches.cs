namespace CoopMarket.Api.Modules.Members;

/// <summary>What other modules may ask about vouches.</summary>
internal interface IVouches
{
    /// <returns>How many members vouch for this one. Those who are suspended or left don't count.</returns>
    Task<int> CountAsync(Guid memberId, CancellationToken cancellationToken);
}
