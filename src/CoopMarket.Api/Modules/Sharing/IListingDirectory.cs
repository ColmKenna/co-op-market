using CoopMarket.Api.Modules.Sharing.Data;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>What other modules may ask about listings.</summary>
internal interface IListingDirectory
{
    Task<ListingOffer?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Stops offering a listing to others, because the members of an exchange agreed on it. Safe to repeat.</summary>
    /// <returns>Whether it is promised to that exchange now. It isn't when it was deleted or promised to another one.</returns>
    Task<bool> ReserveAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken);

    /// <summary>Marks a promised item as on loan. Safe to repeat.</summary>
    Task LendAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken);

    /// <summary>Stops offering a listing, because someone collected the produce or never returned the item. Its owner can offer it again. Safe to repeat.</summary>
    Task CloseAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Offers a listing again, unless it is promised to another exchange. Safe to repeat.</summary>
    Task ReleaseAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken);

    /// <summary>Deletes a listing and its photos for good, even when it is promised or on loan. Safe to repeat.</summary>
    Task TakeDownAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Hides everything a member offers while they are suspended, or shows it again as it was. Safe to repeat.</summary>
    Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken);

    /// <summary>Deletes everything that a member who left offered, with its photos. Safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken cancellationToken);
}

/// <param name="Id">The listing.</param>
/// <param name="MemberId">Who offers it.</param>
/// <param name="Kind">Whether it is lent or given away.</param>
/// <param name="Title">What it is.</param>
/// <param name="Description">What its owner wrote about it.</param>
/// <param name="CanBeAskedFor">Whether it is available, and not past its date.</param>
internal sealed record ListingOffer(Guid Id, Guid MemberId, ListingKind Kind, string Title, string Description, bool CanBeAskedFor);
