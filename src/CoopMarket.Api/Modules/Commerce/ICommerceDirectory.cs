using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>What other modules may ask of Commerce.</summary>
internal interface ICommerceDirectory
{
    /// <summary>Returns the marketplace roles a member holds and their default starting role.</summary>
    Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken);

    Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token);

    /// <returns>The member who owns each of these businesses. Never show their ID to anyone else.</returns>
    Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token);

    Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token);

    /// <returns>A wholesaler's business, or null when this salesperson doesn't represent it now.</returns>
    Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token);

    Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token);

    /// <summary>Hides or restores a member's business profile when they are suspended, reinstated or leaving.</summary>
    Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken);

    /// <summary>Deletes a leaving member's marketplace roles, affiliations, business profile and change history. Safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken cancellationToken);
}

internal sealed record HeldRoles(IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole);

internal sealed record SellerBusiness(Guid Id, string Name, bool IsComplete, bool IsHidden, bool IsNotVatRegistered);

internal sealed record VisibleSeller(Guid Id, CommerceRole Role, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2, string Place,
    string? Postcode, DateTimeOffset JoinedAtUtc, string? Phone);
