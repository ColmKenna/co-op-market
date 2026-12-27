using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members;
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

internal sealed class OrderingData(OrderingDbContext db, ICommerceDirectory commerce, IMemberDirectory members, Orders orders,
    TimeProvider clock)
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

    public async Task<IReadOnlyList<ExportSection>> CollectAsync(ExportedMember member, CancellationToken token)
    {
        var carts = await db.Carts.AsNoTracking().Where(cart => cart.MemberId == member.Id)
            .OrderBy(cart => cart.Role)
            .Select(cart => new
            {
                cart.Role, cart.ChangedAtUtc,
                Products = cart.Lines.OrderBy(line => line.AddedAtUtc)
                    .Select(line => new { line.Name, line.Unit, line.Quantity, line.PriceSeen, line.AddedAtUtc }).ToArray()
            }).ToArrayAsync(token);
        Guid? businessId = (await commerce.FindBusinessAsync(member.Id, token))?.Id;
        return
        [
            new ExportSection("carts", "Your carts", carts),
            new ExportSection("savedAddresses", "Your saved addresses for orders", await db.SavedAddresses.AsNoTracking()
                .Where(address => address.MemberId == member.Id).OrderBy(address => address.Role)
                .Select(address => new
                {
                    address.Role, address.Name, address.Phone, address.Line1, address.Line2, address.Town, address.County,
                    address.Postcode
                }).ToArrayAsync(token)),
            new ExportSection("ordersPlaced", "Orders you placed", await CollectOrdersAsync(
                db.Orders.Where(order => order.BuyerId == member.Id), token)),
            new ExportSection("ordersReceived", "Orders you received", await CollectOrdersAsync(
                db.Orders.Where(order => order.BusinessId == businessId), token)),
            new ExportSection("creditSettings", "Your payment terms and buyers", await CollectCreditSettingsAsync(member.Id, token)),
            new ExportSection("sellerTerms", "What sellers set for you", await CollectSellerTermsAsync(member.Id, token))
        ];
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

    private async Task<object[]> CollectCreditSettingsAsync(Guid memberId, CancellationToken token)
    {
        if (await commerce.FindBusinessAsync(memberId, token) is not { } business)
            return [];

        CreditSettings? settings = await db.CreditSettings.AsNoTracking()
            .SingleOrDefaultAsync(set => set.BusinessId == business.Id, token);
        BuyerAccount[] buyers = await db.BuyerAccounts.AsNoTracking().Where(account => account.BusinessId == business.Id)
            .OrderBy(account => account.CreatedAtUtc).ToArrayAsync(token);
        if (settings is null && buyers.Length == 0)
            return [];

        settings ??= new CreditSettings();
        Dictionary<Guid, string> names = await members.FindNamesAsync([.. buyers.Select(account => account.BuyerId)], token);
        return
        [
            new
            {
                settings.BusinessTerm, settings.PrivateTerm, settings.CreditLimit,
                Buyers = buyers.Select(account => new
                {
                    Name = names.GetValueOrDefault(account.BuyerId), account.Term, account.LimitChoice, account.CreditLimit,
                    account.Status, account.CreatedAtUtc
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
            (await commerce.VisibleSellersAsync([.. accounts.Select(account => account.BusinessId)], token))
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
