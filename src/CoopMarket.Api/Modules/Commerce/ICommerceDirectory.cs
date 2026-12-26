namespace CoopMarket.Api.Modules.Commerce;

/// <summary>What other modules may ask of Commerce.</summary>
internal interface ICommerceDirectory
{
    /// <summary>Deletes a leaving member's marketplace roles, business profile and change history. Safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken cancellationToken);
}
