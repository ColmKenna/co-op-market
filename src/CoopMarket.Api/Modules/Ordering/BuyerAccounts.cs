using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal interface IBuyerAccounts
{
    /// <returns>The businesses that hide their products from this buyer.</returns>
    Task<HashSet<Guid>> FindSellersBlockingAsync(Guid buyerId, CancellationToken token);

    /// <returns>The buyers among these, with the businesses that blocked them.</returns>
    Task<HashSet<(Guid BusinessId, Guid BuyerId)>> FindBlockedAsync(
        Guid[] businessIds, Guid[] buyerIds, CancellationToken token);
}

/// <summary>What applies between one seller and one buyer.</summary>
internal sealed record TradeTerms(PaymentTerm Term, decimal? CreditLimit, BuyerStatus Status);

internal sealed class BuyerAccounts(OrderingDbContext db) : IBuyerAccounts
{
    public Task<HashSet<Guid>> FindSellersBlockingAsync(Guid buyerId, CancellationToken token) =>
        db.BuyerAccounts.Where(account => account.BuyerId == buyerId && account.Status == BuyerStatus.Blocked)
            .Select(account => account.BusinessId).ToHashSetAsync(token);

    public async Task<HashSet<(Guid BusinessId, Guid BuyerId)>> FindBlockedAsync(
        Guid[] businessIds, Guid[] buyerIds, CancellationToken token) =>
        [
            .. (await db.BuyerAccounts
                    .Where(account => account.Status == BuyerStatus.Blocked &&
                                      businessIds.Contains(account.BusinessId) && buyerIds.Contains(account.BuyerId))
                    .Select(account => new { account.BusinessId, account.BuyerId }).ToArrayAsync(token))
                .Select(account => (account.BusinessId, account.BuyerId))
        ];

    /// <returns>What applies with each of these sellers, for a buyer who buys in this role.</returns>
    public async Task<Dictionary<Guid, TradeTerms>> FindTermsAsync(
        Guid[] businessIds, Guid buyerId, CommerceRole role, CancellationToken token)
    {
        Dictionary<Guid, CreditSettings> settings = await db.CreditSettings.AsNoTracking()
            .Where(set => businessIds.Contains(set.BusinessId)).ToDictionaryAsync(set => set.BusinessId, token);
        Dictionary<Guid, BuyerAccount> accounts = await db.BuyerAccounts.AsNoTracking()
            .Where(account => account.BuyerId == buyerId && businessIds.Contains(account.BusinessId))
            .ToDictionaryAsync(account => account.BusinessId, token);
        return businessIds.ToDictionary(id => id, id =>
            Resolve(settings.GetValueOrDefault(id) ?? new CreditSettings(), accounts.GetValueOrDefault(id), role));
    }

    internal static TradeTerms Resolve(CreditSettings settings, BuyerAccount? account, CommerceRole role) => new(
        account?.Term ?? (role == CommerceRole.Customer ? settings.PrivateTerm : settings.BusinessTerm),
        account?.LimitChoice switch
        {
            LimitChoice.Unlimited => null,
            LimitChoice.Own => account.CreditLimit,
            _ => settings.CreditLimit
        },
        account?.Status ?? BuyerStatus.Active);
}
