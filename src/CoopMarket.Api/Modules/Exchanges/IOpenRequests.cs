namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the Sharing and Moderation modules may ask about the requests for a listing.</summary>
internal interface IOpenRequests
{
    /// <returns>The members waiting for an answer.</returns>
    Task<List<Guid>> FindSeekersAsync(Guid listingId, CancellationToken cancellationToken);

    /// <summary>Closes the listing's open requests and any exchange without agreed terms, and tells the members who made them. Call it before deleting the listing.</summary>
    Task CloseForListingAsync(Guid listingId, CancellationToken cancellationToken);

    /// <summary>
    ///     Closes everything about a listing that a moderator removed, except a loan that has started, and tells the members
    ///     who asked for it. Call it after removing the listing. Safe to repeat.
    /// </summary>
    Task CloseForRemovedListingAsync(Guid listingId, CancellationToken cancellationToken);
}
