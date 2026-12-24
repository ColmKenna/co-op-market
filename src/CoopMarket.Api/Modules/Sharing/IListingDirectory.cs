using CoopMarket.Api.Modules.Sharing.Data;

namespace CoopMarket.Api.Modules.Sharing;

/// <summary>What other modules may ask about listings.</summary>
internal interface IListingDirectory
{
    Task<ListingOffer?> FindAsync(Guid id, CancellationToken cancellationToken);
}

/// <param name="Id">The listing.</param>
/// <param name="MemberId">Who offers it.</param>
/// <param name="Kind">Whether it is lent or given away.</param>
/// <param name="Title">What it is.</param>
/// <param name="CanBeAskedFor">Whether it is available, and not past its date.</param>
internal sealed record ListingOffer(Guid Id, Guid MemberId, ListingKind Kind, string Title, bool CanBeAskedFor);
