using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;

namespace CoopMarket.Api.Modules.Catalogue;

/// <param name="MemberId">Who works on it now.</param>
/// <param name="Business">Null when the member owns it and has yet to start a business.</param>
/// <param name="SellerRole">In which role the business sells these products.</param>
/// <param name="IsOwner">Otherwise the member is a salesperson who represents the business.</param>
internal sealed record SellerCatalogue(Guid MemberId, SellerBusiness? Business, CommerceRole SellerRole, bool IsOwner);

/// <summary>Whose products a member may manage: their own, or as a salesperson those of the wholesalers they represent now.</summary>
internal sealed class SellerCatalogues(IMemberDirectory members, ICommerceDirectory commerce)
{
    /// <param name="businessId">Salespeople have to say which business. For sellers it is their own.</param>
    /// <returns>Null when the member may not manage it.</returns>
    public async Task<SellerCatalogue?> FindAsync(HttpContext context, Guid? businessId, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member || context.GetActiveCommerceRole() is not { } role)
            return null;

        bool isOwner = role != CommerceRole.Salesperson;
        SellerBusiness? business = isOwner
            ? await commerce.FindBusinessAsync(member.Id, token)
            : businessId is { } id ? await commerce.FindRepresentedAsync(id, member.Id, token) : null;
        if (business is { IsHidden: true } || (business is null && !isOwner) || (businessId is not null && businessId != business?.Id))
            return null;
        return new SellerCatalogue(member.Id, business, isOwner ? role : CommerceRole.Wholesaler, isOwner);
    }
}
