using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering;

namespace CoopMarket.Api.Modules.Catalogue;

/// <summary>Which sellers a buyer may see: those that trade, and that didn't block this buyer.</summary>
internal sealed class BuyerSellers(ICommerceDirectory commerce, IBuyerAccounts accounts)
{
    public async Task<List<VisibleSeller>> FindAsync(Guid[] businessIds, Guid buyerId, CancellationToken token)
    {
        Task<List<VisibleSeller>> visible = commerce.VisibleSellersAsync(businessIds, token);
        Task<HashSet<Guid>> blocking = accounts.FindSellersBlockingAsync(buyerId, token);
        await Task.WhenAll(visible, blocking);
        HashSet<Guid> blockedIds = await blocking;
        return [.. (await visible).Where(seller => !blockedIds.Contains(seller.Id))];
    }
}
