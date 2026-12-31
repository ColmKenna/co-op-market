namespace CoopMarket.Api.Modules.Sharing;

/// <summary>What the Exchanges module may ask about reviews written after community projects.</summary>
internal interface IProjectReputation
{
    /// <returns>Review count and rating sum for each of the members who have project reviews, by ID.</returns>
    Task<Dictionary<Guid, ReviewTotals>> FindTotalsAsync(
        IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <returns>The newest <paramref name="take" /> reviews written about a member after community projects.</returns>
    Task<IReadOnlyList<MemberReviewEntry>> FindAboutAsync(
        Guid memberId, int take, CancellationToken cancellationToken);
}

/// <param name="Count">How many reviews.</param>
/// <param name="Sum">The sum of their ratings.</param>
internal sealed record ReviewTotals(int Count, long Sum);

/// <summary>A review about a member from either an exchange or a community project.</summary>
internal sealed record MemberReviewEntry(
    Guid ContextId, Guid AuthorId, int Rating, string Comment, DateTimeOffset CreatedAtUtc, DateTimeOffset? EditedAtUtc);
