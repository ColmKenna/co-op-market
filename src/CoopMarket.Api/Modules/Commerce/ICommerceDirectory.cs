using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>What other modules may ask of Commerce.</summary>
internal interface ICommerceDirectory
{
    /// <summary>Returns the marketplace roles a member holds and their default starting role.</summary>
    Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken);

    /// <summary>Deletes a leaving member's marketplace roles, business profile and change history. Safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken cancellationToken);
}

internal sealed record HeldRoles(IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole);
