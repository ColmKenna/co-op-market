using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal interface IOrderingDirectory
{
    /// <returns>Whether the member has orders, bought or sold, that are still open or not paid for.</returns>
    Task<bool> HasUnfinishedAsync(Guid memberId, CancellationToken token);

    /// <summary>Orders and invoices stay, because tax law asks for them, and so does what the member wrote about others. Call this before the member's business is erased. It is safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken token);

    /// <summary>Generates one individual order and VAT invoice per committed member of a consolidated group order.</summary>
    Task<CreatedGroupInvoice[]> CreateGroupPurchaseInvoicesAsync(CreateGroupInvoicesInput input, CancellationToken token);

    /// <summary>Purchase history for a Retailer scoped strictly to one Wholesaler.</summary>
    Task<RetailerOrderHistoryItem[]> FindRetailerPurchaseHistoryAsync(
        Guid wholesalerBusinessId, Guid retailerMemberId, CancellationToken token);

    /// <summary>Non-cancelled orders received by a Wholesaler in a date window for sales-team reporting.</summary>
    Task<WholesalerOrderMetric[]> FindWholesalerSalesOrdersAsync(
        Guid wholesalerBusinessId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken token);

    /// <summary>Most recent non-cancelled order timestamp per (Wholesaler, Buyer) pair.</summary>
    Task<Dictionary<(Guid WholesalerBusinessId, Guid BuyerMemberId), DateTimeOffset>> FindLastOrderDatesAsync(
        Guid[] wholesalerBusinessIds, Guid[] buyerMemberIds, CancellationToken token);
}

internal sealed record RetailerOrderHistoryItem(
    Guid OrderId, long OrderNumber, DateTimeOffset PlacedAtUtc, string Status,
    decimal Total, int ItemCount, string[] ProductNames);

internal sealed record WholesalerOrderMetric(
    Guid OrderId, Guid BuyerMemberId, DateTimeOffset PlacedAtUtc, decimal Total);

internal sealed class OrderingData(OrderingDbContext db, ICommerceDirectory commerce, Orders orders,
    GroupPurchaseInvoicing groupInvoicing, IServiceScopeFactory scopeFactory, TimeProvider clock)
    : IMemberDataSource, IOrderingDirectory
{
    public Task<CreatedGroupInvoice[]> CreateGroupPurchaseInvoicesAsync(
        CreateGroupInvoicesInput input, CancellationToken token) =>
        groupInvoicing.CreateAsync(input, token);

    public async Task<RetailerOrderHistoryItem[]> FindRetailerPurchaseHistoryAsync(
        Guid wholesalerBusinessId, Guid retailerMemberId, CancellationToken token)
    {
        var rows = await db.Orders.AsNoTracking()
            .Where(o => o.BusinessId == wholesalerBusinessId
                        && o.SellerRole == Commerce.Data.CommerceRole.Wholesaler
                        && o.BuyerId == retailerMemberId
                        && o.Status != OrderStatus.Cancelled)
            .OrderByDescending(o => o.PlacedAtUtc)
            .ThenByDescending(o => o.Number)
            .Take(20)
            .Select(o => new
            {
                o.Id,
                o.Number,
                o.PlacedAtUtc,
                o.Status,
                o.Total,
                ProductNames = o.Lines.OrderBy(l => l.Position).Select(l => l.Name).ToArray()
            })
            .ToArrayAsync(token);

        return
        [
            .. rows.Select(r => new RetailerOrderHistoryItem(
                r.Id, r.Number, r.PlacedAtUtc, r.Status.ToString(),
                r.Total, r.ProductNames.Length, r.ProductNames))
        ];
    }

    public async Task<WholesalerOrderMetric[]> FindWholesalerSalesOrdersAsync(
        Guid wholesalerBusinessId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken token) =>
        await db.Orders.AsNoTracking()
            .Where(o => o.BusinessId == wholesalerBusinessId
                        && o.SellerRole == Commerce.Data.CommerceRole.Wholesaler
                        && o.Status != OrderStatus.Cancelled
                        && o.PlacedAtUtc >= fromUtc
                        && o.PlacedAtUtc <= toUtc)
            .OrderByDescending(o => o.PlacedAtUtc)
            .Select(o => new WholesalerOrderMetric(o.Id, o.BuyerId, o.PlacedAtUtc, o.Total))
            .ToArrayAsync(token);

    public async Task<Dictionary<(Guid WholesalerBusinessId, Guid BuyerMemberId), DateTimeOffset>> FindLastOrderDatesAsync(
        Guid[] wholesalerBusinessIds, Guid[] buyerMemberIds, CancellationToken token)
    {
        if (wholesalerBusinessIds.Length == 0 || buyerMemberIds.Length == 0)
            return [];

        Guid[] wIds = [.. wholesalerBusinessIds.Distinct()];
        Guid[] bIds = [.. buyerMemberIds.Distinct()];
        var rows = await db.Orders.AsNoTracking()
            .Where(o => o.SellerRole == Commerce.Data.CommerceRole.Wholesaler
                        && o.Status != OrderStatus.Cancelled
                        && wIds.Contains(o.BusinessId)
                        && bIds.Contains(o.BuyerId))
            .GroupBy(o => new { o.BusinessId, o.BuyerId })
            .Select(g => new { g.Key.BusinessId, g.Key.BuyerId, LastPlacedAtUtc = g.Max(o => o.PlacedAtUtc) })
            .ToArrayAsync(token);

        return rows.ToDictionary(r => (r.BusinessId, r.BuyerId), r => r.LastPlacedAtUtc);
    }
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
        await db.Ratings.Where(rating => !rating.IsByBuyer && rating.BuyerId == memberId).ExecuteDeleteAsync(token);
        // Their products are about to go for good, and the names are theirs.
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
        {
            await db.CartLines.Where(line => line.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.BuyerAccounts.Where(account => account.BusinessId == business.Id).ExecuteDeleteAsync(token);
            await db.Ratings.Where(rating => rating.IsByBuyer && rating.BusinessId == business.Id).ExecuteDeleteAsync(token);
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
        // CommerceData collects concurrently. Keep its context separate from these lookups.
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        ICommerceDirectory directory = scope.ServiceProvider.GetRequiredService<ICommerceDirectory>();
        CreditSettings? settings = null;
        BuyerAccount[] buyers = [];
        object[] received = [];
        Guid? businessId = null;
        if (await directory.FindBusinessAsync(member.Id, token) is { } business)
        {
            businessId = business.Id;
            settings = await db.CreditSettings.AsNoTracking()
                .SingleOrDefaultAsync(set => set.BusinessId == business.Id, token);
            buyers = await db.BuyerAccounts.AsNoTracking().Where(account => account.BusinessId == business.Id)
                .OrderBy(account => account.CreatedAtUtc).ToArrayAsync(token);
            received = await CollectOrdersAsync(db.Orders.Where(order => order.BusinessId == business.Id), isSeller: true, token);
        }

        var addresses = await db.SavedAddresses.AsNoTracking()
            .Where(address => address.MemberId == member.Id).OrderBy(address => address.Role)
            .Select(address => new
            {
                address.Role, address.Name, address.Phone, address.Line1, address.Line2, address.Town, address.County,
                address.Postcode
            }).ToArrayAsync(token);
        object[] placed = await CollectOrdersAsync(db.Orders.Where(order => order.BuyerId == member.Id), isSeller: false, token);
        var given = await db.Ratings.AsNoTracking().Where(rating => rating.AuthorId == member.Id)
            .OrderBy(rating => rating.CreatedAtUtc)
            .Join(db.Orders, rating => rating.OrderId, order => order.Id, (rating, order) => new
            {
                Order = order.Number, rating.Stars, rating.Text, rating.Topics, rating.CreatedAtUtc, rating.RemovedAtUtc
            }).ToArrayAsync(token);
        // Never says who wrote them, or about which order. Their order here is random too.
        var ratings = (await db.Ratings.AsNoTracking()
                .Where(rating => rating.RemovedAtUtc == null &&
                                 (rating.IsByBuyer ? rating.BusinessId == businessId : rating.BuyerId == member.Id))
                .OrderBy(rating => rating.Month).ThenBy(rating => rating.Id).ToArrayAsync(token))
            .Select(rating => new { By = rating.AuthorRole, rating.Month, rating.Stars, rating.Text, rating.Topics }).ToArray();
        object[] terms = await CollectSellerTermsAsync(member.Id, directory, token);
        return new PendingExportSections([.. buyers.Select(account => account.BuyerId)], names =>
        [
            new ExportSection("carts", "Your carts", carts),
            new ExportSection("savedAddresses", "Your saved addresses for orders", addresses),
            new ExportSection("ordersPlaced", "Orders you placed", placed),
            new ExportSection("ordersReceived", "Orders you received", received),
            new ExportSection("ratingsGiven", "Ratings you gave after orders", given),
            new ExportSection("ratingsReceived", "Ratings about you after orders", ratings),
            new ExportSection("creditSettings", "Your payment terms and buyers", CreditDetails(settings, buyers, names)),
            new ExportSection("sellerTerms", "What sellers set for you", terms)
        ]);
    }

    private static async Task<object[]> CollectOrdersAsync(
        IQueryable<Order> orders, bool isSeller, CancellationToken token) =>
    [
        .. (await orders.AsNoTracking().Include(order => order.Lines).Include(order => order.Vats).Include(order => order.Invoice)
                .Include(order => order.Steps).Include(order => order.Withdrawals).Include(order => order.Dispute)
                .ThenInclude(dispute => dispute!.Messages).Include(order => order.Payments).Include(order => order.CreditNotes)
                .ThenInclude(note => note.Vats).AsSplitQuery().OrderBy(order => order.PlacedAtUtc).ThenBy(order => order.Number).ToArrayAsync(token))
            .Select(order => new
            {
                order.Number, order.PlacedAtUtc, order.Status, order.Seller, order.Buyer, order.DeliverTo, order.Reference,
                order.WishedOn, order.Term, order.PricesIncludeVat, order.Goods, order.DeliveryFee, order.Net, order.Vat, order.Total,
                order.IsGroupPurchase, order.GroupName,
                Lines = order.Lines.OrderBy(line => line.Position)
                    .Select(line => new
                    {
                        line.Name, line.Sku, line.Unit, line.Quantity, line.UnitPrice, line.VatRate, line.Total, line.IsFinalSale,
                        WithdrawnAtUtc = order.Withdrawals.SingleOrDefault(withdrawal => withdrawal.Id == line.WithdrawalId)?.AtUtc
                    })
                    .ToArray(),
                Dispute = order.Dispute is not { } dispute ? null : new
                {
                    dispute.OpenedAtUtc, dispute.ClosedAtUtc, dispute.IsClosedByBuyer,
                    Messages = dispute.Messages.OrderBy(message => message.SentAtUtc)
                        .Select(message => new { From = message.IsFromBuyer ? "Buyer" : "Seller", message.Text, message.SentAtUtc }).ToArray()
                },
                order.DeliveredOn, order.ExpectedOn, order.Courier, order.Tracking, order.CancelReason,
                Steps = order.Steps.OrderBy(step => step.AtUtc).ThenBy(step => step.Status)
                    .Select(step => new { step.Status, step.AtUtc }).ToArray(),
                VatRates = order.Vats.OrderBy(vat => vat.Rate).Select(vat => new { vat.Rate, vat.Net, vat.Amount }).ToArray(),
                Invoice = new
                {
                    order.Invoice.Number, order.Invoice.IssuedOn, order.Invoice.DueOn, order.Invoice.Status, order.Invoice.Paid,
                    order.Invoice.Credited, order.Invoice.PaymentInstructions
                },
                // The notes are the seller's own.
                Payments = order.Payments.OrderBy(payment => payment.RecordedAtUtc).Select(payment => new
                {
                    payment.Amount, payment.PaidOn, payment.Method, payment.Reference, Notes = isSeller ? payment.Notes : null,
                    payment.RecordedAtUtc, payment.UndoneAtUtc, payment.UndoReason
                }).ToArray(),
                CreditNotes = order.CreditNotes.OrderBy(note => note.Number).Select(note => new
                {
                    note.Number, note.IssuedOn, note.Total, note.Reason,
                    VatRates = note.Vats.OrderBy(vat => vat.Rate).Select(vat => new { vat.Rate, vat.Net, vat.Amount }).ToArray()
                }).ToArray()
            })
    ];

    private static object[] CreditDetails(CreditSettings? settings, BuyerAccount[] buyers, ExportedNames names)
    {
        if (settings is null && buyers.Length == 0)
            return [];

        settings ??= new CreditSettings();
        return
        [
            new
            {
                settings.BusinessTerm, settings.PrivateTerm, settings.CreditLimit, settings.PaymentInstructions,
                Buyers = buyers.Select(account => new
                {
                    Name = names[account.BuyerId], account.Term, account.LimitChoice, account.CreditLimit,
                    account.Status, account.AtRiskSinceUtc, account.CreatedAtUtc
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
                account.Status, account.AtRiskSinceUtc, account.CreatedAtUtc
            })
        ];
    }
}
