namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What other modules may ask about how members were reviewed.</summary>
internal interface IReputation
{
    /// <returns>A summary for each of the members who have reviews, by ID.</returns>
    Task<Dictionary<Guid, ReviewSummary>> FindAsync(IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}

/// <param name="Count">How many reviews there are.</param>
/// <param name="Average">Their average rating out of 5, to one decimal.</param>
internal sealed record ReviewSummary(int Count, double Average);
