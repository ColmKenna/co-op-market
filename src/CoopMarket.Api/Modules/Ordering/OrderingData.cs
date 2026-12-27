using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal interface IOrderingDirectory
{
    /// <returns>Whether the member has orders, bought or sold, that are still open or not paid for.</returns>
    Task<bool> HasUnfinishedAsync(Guid memberId, CancellationToken token);

    /// <summary>Orders and invoices stay, because tax law asks for them. Call this before the member's business is erased. It is safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken token);
}

internal sealed class OrderingData(OrderingDbContext db, ICommerceDirectory commerce, Orders orders,
    IServiceScopeFactory scopeFactory, TimeProvider clock)
    : IMemberDataSource, IOrderingDirectory
{
    public async Task<bool> HasUnfinishedAsync(Guid memberId, CancellationToken token) =>
        (await orders.FindUnfinishedAsync(memberId, token)).Length > 0;

    public async Task EraseAsync(Guid memberId, CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        await db.OutgoingAlerts.Where(alert => alert.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.SavedAddresses.Where(address => address.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.Orders.Where(order => order.BuyerId == memberId && order.BuyerLeftAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(order => order.BuyerLeftAtUtc, now), token);
        await db.Carts.Where(cart => cart.MemberId == memberId).ExecuteDeleteAsync(token);
        await db.BuyerAccounts.Where(account => account.BuyerId == memberId).ExecuteDeleteAsync(token);
        // Their products are about to go for good, and the names are theirs.
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
        {
            await db.CartLines.Where(line => line.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.BuyerAccounts.Where(account => account.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.CreditSettings.Where(settings => settings.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.SellerLedgers.Where(ledger => ledger.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.Orders.Where(order => order.BusinessId == business.Id && order.SellerLeftAtUtc == null)
                .ExecuteUpdateAsync(update => update.SetProperty(order => order.SellerLeftAtUtc, now), token);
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
        SellerBusiness? business = await AskCommerceAsync(commerce => commerce.FindBusinessAsync(member.Id, token));
        CreditSettings? settings = business is null ? null : await db.CreditSettings.AsNoTracking()
            .SingleOrDefaultAsync(set => set.BusinessId == business.Id, token);
        BuyerAccount[] buyers = business is null ? [] : await db.BuyerAccounts.AsNoTracking()
            .Where(account => account.BusinessId == business.Id).OrderBy(account => account.CreatedAtUtc).ToArrayAsync(token);
        object[] sellerTerms = await CollectSellerTermsAsync(member.Id, token);

        Guid? businessId = business?.Id;
        var addresses = await db.SavedAddresses.AsNoTracking()
            .Where(address => address.MemberId == member.Id).OrderBy(address => address.Role)
            .Select(address => new
            {
                address.Role, address.Name, address.Phone, address.Line1, address.Line2, address.Town, address.County,
                address.Postcode
            }).ToArrayAsync(token);
        object[] placed = await CollectOrdersAsync(db.Orders.Where(order => order.BuyerId == member.Id), token);
        object[] received = business is null
            ? []
            : await CollectOrdersAsync(db.Orders.Where(order => order.BusinessId == businessId), token);

        return new PendingExportSections([.. buyers.Select(account => account.BuyerId)], names =>
        [
            new ExportSection("carts", "Your carts", carts),
            new ExportSection("savedAddresses", "Your saved addresses for orders", addresses),
            new ExportSection("ordersPlaced", "Orders you placed", placed),
            new ExportSection("ordersReceived", "Orders you received", received),
            new ExportSection("creditSettings", "Your payment terms and buyers", DescribeCreditSettings(settings, buyers, names)),
            new ExportSection("sellerTerms", "What sellers set for you", sellerTerms)
        ]);
    }

    private static async Task<object[]> CollectOrdersAsync(IQueryable<Order> orders, CancellationToken token) =>
    [
        .. (await orders.AsNoTracking().Include(order => order.Lines).Include(order => order.Vats).Include(order => order.Invoice)
                .AsSplitQuery().OrderBy(order => order.PlacedAtUtc).ThenBy(order => order.Number).ToArrayAsync(token))
            .Select(order => new
            {
                order.Number, order.PlacedAtUtc, order.Status, order.Seller, order.Buyer, order.DeliverTo, order.Reference,
                order.WishedOn, order.Term, order.PricesIncludeVat, order.Goods, order.DeliveryFee, order.Net, order.Vat, order.Total,
                Lines = order.Lines.OrderBy(line => line.Position)
                    .Select(line => new { line.Name, line.Sku, line.Unit, line.Quantity, line.UnitPrice, line.VatRate, line.Total })
                    .ToArray(),
                VatRates = order.Vats.OrderBy(vat => vat.Rate).Select(vat => new { vat.Rate, vat.Net, vat.Amount }).ToArray(),
                Invoice = new { order.Invoice.Number, order.Invoice.IssuedOn, order.Invoice.DueOn, order.Invoice.Status }
            })
    ];

    private static object[] DescribeCreditSettings(CreditSettings? settings, BuyerAccount[] buyers, ExportedNames names)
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
                    Name = names[account.BuyerId], account.Term, account.LimitChoice, account.CreditLimit, account.Status,
                    account.CreatedAtUtc
                }).ToArray()
            }
        ];
    }

    /// <summary>Leaves out the sellers that blocked them. The page says so.</summary>
    private async Task<object[]> CollectSellerTermsAsync(Guid memberId, CancellationToken token)
    {
        BuyerAccount[] accounts = await db.BuyerAccounts.AsNoTracking()
            .Where(account => account.BuyerId == memberId && account.Status != BuyerStatus.Blocked)
            .OrderBy(account => account.CreatedAtUtc).ToArrayAsync(token);
        Dictionary<Guid, string> names =
            (await AskCommerceAsync(
                commerce => commerce.VisibleSellersAsync([.. accounts.Select(account => account.BusinessId)], token)))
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

    /// <summary>In a scope of its own, because Commerce collects its part of the copy on its context at the same time.</summary>
    private async Task<TAnswer> AskCommerceAsync<TAnswer>(Func<ICommerceDirectory, Task<TAnswer>> ask)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<ICommerceDirectory>());
    }
}
