using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal interface IOrderingDirectory
{
    /// <summary>Call this before the member's business is erased. It is safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken token);
}

internal sealed class OrderingData(OrderingDbContext db, ICommerceDirectory commerce, IServiceScopeFactory scopeFactory)
    : IMemberDataSource, IOrderingDirectory
{
    public async Task EraseAsync(Guid memberId, CancellationToken token)
    {
        await db.Carts.Where(cart => cart.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.BuyerAccounts.Where(account => account.BuyerId == memberId).ExecuteDeleteAsync(token);
        // Their products are about to go for good, and the names are theirs.
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
        {
            await db.CartLines.Where(line => line.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.BuyerAccounts.Where(account => account.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.CreditSettings.Where(settings => settings.BusinessId == business.Id).ExecuteDeleteAsync(token);
        }
    }

    public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken token)
    {
        var carts = await db.Carts.AsNoTracking().Where(cart => cart.MemberId == member.Id)
            .OrderBy(cart => cart.Role)
            .Select(cart => new
            {
                cart.Role, cart.ChangedAtUtc,
                Products = cart.Lines.OrderBy(line => line.AddedAtUtc)
                    .Select(line => new { line.Name, line.Unit, line.Quantity, line.PriceSeen, line.AddedAtUtc }).ToArray()
            }).ToArrayAsync(token);
        // CommerceData collects concurrently. Keep its context separate from these lookups.
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        ICommerceDirectory directory = scope.ServiceProvider.GetRequiredService<ICommerceDirectory>();
        CreditSettings? settings = null;
        BuyerAccount[] buyers = [];
        if (await directory.FindBusinessAsync(member.Id, token) is { } business)
        {
            settings = await db.CreditSettings.AsNoTracking()
                .SingleOrDefaultAsync(set => set.BusinessId == business.Id, token);
            buyers = await db.BuyerAccounts.AsNoTracking().Where(account => account.BusinessId == business.Id)
                .OrderBy(account => account.CreatedAtUtc).ToArrayAsync(token);
        }

        object[] terms = await CollectSellerTermsAsync(member.Id, directory, token);
        return new PendingExportSections([.. buyers.Select(account => account.BuyerId)], names =>
        [
            new ExportSection("carts", "Your carts", carts),
            new ExportSection("creditSettings", "Your payment terms and buyers", CreditDetails(settings, buyers, names)),
            new ExportSection("sellerTerms", "What sellers set for you", terms)
        ]);
    }

    private static object[] CreditDetails(CreditSettings? settings, BuyerAccount[] buyers, ExportedNames names)
    {
        if (settings is null && buyers.Length == 0)
            return [];

        settings ??= new CreditSettings();
        return
        [
            new
            {
                settings.BusinessTerm, settings.PrivateTerm, settings.CreditLimit,
                Buyers = buyers.Select(account => new
                {
                    Name = names[account.BuyerId], account.Term, account.LimitChoice, account.CreditLimit,
                    account.Status, account.CreatedAtUtc
                }).ToArray()
            }
        ];
    }

    /// <summary>Leaves out the sellers that blocked them. The page says so.</summary>
    private async Task<object[]> CollectSellerTermsAsync(Guid memberId, ICommerceDirectory directory, CancellationToken token)
    {
        BuyerAccount[] accounts = await db.BuyerAccounts.AsNoTracking()
            .Where(account => account.BuyerId == memberId && account.Status != BuyerStatus.Blocked)
            .OrderBy(account => account.CreatedAtUtc).ToArrayAsync(token);
        Dictionary<Guid, string> names =
            (await directory.VisibleSellersAsync([.. accounts.Select(account => account.BusinessId)], token))
            .DistinctBy(seller => seller.Id).ToDictionary(seller => seller.Id, seller => seller.Name);
        return
        [
            .. accounts.Select(account => new
            {
                Seller = names.GetValueOrDefault(account.BusinessId), account.Term, account.LimitChoice, account.CreditLimit,
                account.Status, account.CreatedAtUtc
            })
        ];
    }
}
