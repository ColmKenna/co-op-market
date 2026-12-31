using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

/// <param name="WaitingCount">How many orders this seller has yet to start on.</param>
/// <param name="Waiting">The oldest of them.</param>
/// <param name="Revenue">Of this month so far, without VAT.</param>
/// <param name="RevenueBefore">Of last month up to the same day, without VAT.</param>
internal sealed record SalesOverview(
    int WaitingCount, IReadOnlyList<OrderSummary> Waiting, decimal Revenue, decimal RevenueBefore,
    IReadOnlyList<BestSeller> BestSellers);

/// <param name="Name">As it was called when it was last sold.</param>
/// <param name="Quantity">Without what private customers returned because they changed their mind.</param>
internal sealed record BestSeller(string Name, int Quantity);

/// <summary>What an order needs from a member. The first is the most urgent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OrderTask>))]
internal enum OrderTask
{
    /// <summary>They bought it, and it should be paid for by now.</summary>
    Pay = 0,

    /// <summary>The other side wrote the last message in an open dispute.</summary>
    Answer = 1,

    /// <summary>They sold it, and have yet to start on it.</summary>
    Send = 2,

    /// <summary>They bought it, and the seller says that it arrived.</summary>
    Confirm = 3
}

internal sealed record PendingOrder(OrderTask Task, OrderSummary Order);

/// <param name="PendingCount">How many orders need something from this member.</param>
/// <param name="Pending">The most urgent of them, the most urgent first.</param>
/// <param name="OnItsWay">The order that was sent to them last. Null when nothing is on its way.</param>
internal sealed record PurchaseOverview(int PendingCount, IReadOnlyList<PendingOrder> Pending, OrderSummary? OnItsWay);

/// <param name="County">Where the member wants things delivered. Null when they never said.</param>
/// <param name="Wholesalers">When the county is known, only those that deliver there.</param>
internal sealed record SuggestedWholesalers(string? County, IReadOnlyList<SuggestedWholesaler> Wholesalers,
    IReadOnlyList<DashboardCategory> Categories, IReadOnlyList<DashboardCategory> FrequentCategories,
    IReadOnlyList<CategoryBranch> Branches);

internal sealed record SuggestedWholesaler(Guid Id, string Name, string Place, int Products, RatingSummary? Rating);

internal sealed record DashboardRetailer(Guid Id, string Name, string Place, int Products, RatingSummary? Rating);

internal sealed record CustomerDashboardOverview(
    PurchaseOverview Purchases, int OrderCount, string? County,
    IReadOnlyList<DashboardCategory> Categories, IReadOnlyList<DashboardPick> Picks,
    IReadOnlyList<DashboardRetailer> Retailers, IReadOnlyList<CustomerUpdate> News, IReadOnlyList<DashboardCategory> FrequentCategories,
    IReadOnlyList<CategoryBranch> Branches, CustomerGroups BuyingGroups);

/// <summary>What sellers and retailers see on their home page.</summary>
internal sealed class Dashboards(
    OrderingDbContext db, ICommerceDirectory commerce, ICatalogueDirectory catalogue, Ratings ratings, TimeProvider clock)
{
    public const int WaitingLimit = 5;
    public const int BestSellerLimit = 5;
    public const int PendingLimit = 10;
    public const int WholesalerLimit = 6;
    public const int RetailerLimit = 6;

    public async Task<SalesOverview> ShowSalesAsync(Guid memberId, CancellationToken token)
    {
        if (await commerce.FindBusinessAsync(memberId, token) is not { } business)
            return new SalesOverview(0, [], 0, 0, []);

        IQueryable<Order> sold = db.Orders.AsNoTracking().Where(order => order.BusinessId == business.Id);
        IQueryable<Order> waiting = sold.Where(order => order.Status == OrderStatus.Placed);
        OrderSummary[] oldest = await waiting.OrderBy(order => order.PlacedAtUtc).ThenBy(order => order.Number)
            .Take(WaitingLimit + 1).Select(Orders.Summarize(memberId)).ToArrayAsync(token);
        int count = oldest.Length;
        if (count > WaitingLimit)
        {
            oldest = oldest[..WaitingLimit];
            count = await waiting.CountAsync(token);
        }

        DateOnly today = Ireland.Today(clock);
        DateOnly month = today.AddDays(1 - today.Day);
        IQueryable<Order> thisMonth = PlacedIn(month, today);
        // A short month ends sooner, so its last day stands for the days that it doesn't have.
        IQueryable<Order> lastMonth = PlacedIn(month.AddMonths(-1), today.AddMonths(-1));
        BestSeller[] best = await thisMonth.SelectMany(order => order.Lines, (order, line) => new { order.Number, Line = line })
            .Where(sale => sale.Line.WithdrawalId == null)
            .GroupBy(sale => sale.Line.ProductId)
            .Select(group => new
            {
                group.Key, Quantity = group.Sum(sale => sale.Line.Quantity),
                group.OrderByDescending(sale => sale.Number).First().Line.Name
            })
            .OrderByDescending(product => product.Quantity).ThenBy(product => product.Key)
            .Take(BestSellerLimit).Select(product => new BestSeller(product.Name, product.Quantity)).ToArrayAsync(token);
        return new SalesOverview(count, oldest, await EarnedAsync(thisMonth), await EarnedAsync(lastMonth), best);

        IQueryable<Order> PlacedIn(DateOnly first, DateOnly last)
        {
            DateTimeOffset from = Ireland.StartOf(first), until = Ireland.StartOf(last.AddDays(1));
            return sold.Where(order => order.Status != OrderStatus.Cancelled && order.PlacedAtUtc >= from && order.PlacedAtUtc < until);
        }

        // Credit notes belong to the month of the order. Deduct their totals and add back any VAT.
        Task<decimal> EarnedAsync(IQueryable<Order> orders)
        {
            var credits = orders.SelectMany(order => order.CreditNotes);
            return orders.Select(order => order.Net)
                .Concat(credits.Select(note => -note.Total))
                .Concat(credits.SelectMany(note => note.Vats).Select(vat => vat.Amount))
                .SumAsync(token);
        }
    }

    public Task<PurchaseOverview> ShowPurchasesAsync(Guid memberId, CancellationToken token) =>
        ShowPurchasesAsync(memberId, includeSales: true, token);

    public async Task<CustomerDashboardOverview> ShowCustomerAsync(
        Guid memberId, string? memberArea, CancellationToken token)
    {
        PurchaseOverview purchases = await ShowPurchasesAsync(memberId, includeSales: false, token);
        int orderCount = await db.Orders.AsNoTracking()
            .CountAsync(order => order.BuyerId == memberId && order.BuyerRole == CommerceRole.Customer, token);
        string? county = await CustomerCountyAsync(memberId, memberArea, token);

        Guid? ownId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        var bought = await PurchasedProductsAsync(memberId, CommerceRole.Customer, token);
        CustomerDiscovery discovery = await catalogue.FindCustomerDiscoveryAsync(memberId, county, bought, token);
        DashboardSellerSource[] eligibleRetailers =
            [.. discovery.Retailers.Where(retailer => retailer.Id != ownId)];
        DashboardRetailer[] rankedRetailers = [];
        if (eligibleRetailers.Length > 0)
        {
            var scores = await ratings.SummarizeSellersAsync([.. eligibleRetailers.Select(retailer => retailer.Id)], token);
            rankedRetailers =
            [
                .. eligibleRetailers
                    .Select(retailer => new DashboardRetailer(
                        retailer.Id, retailer.Name, retailer.Place, retailer.ProductCount,
                        scores.GetValueOrDefault((retailer.Id, CommerceRole.Retailer))))
                    .OrderByDescending(retailer => retailer.Rating?.Average)
                    .ThenByDescending(retailer => retailer.Products)
                    .ThenBy(retailer => retailer.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(RetailerLimit)
            ];
        }

        return new CustomerDashboardOverview(
            purchases, orderCount, county, discovery.Browser.Categories, discovery.Picks, rankedRetailers,
            discovery.News, discovery.Browser.Frequent, discovery.Browser.Branches, discovery.BuyingGroups);
    }

    public async Task<CustomerNewsPage> ShowNewsAsync(Guid memberId, string? memberArea, int page, CancellationToken token)
    {
        string? county = await CustomerCountyAsync(memberId, memberArea, token);
        return await catalogue.FindCustomerNewsAsync(memberId, county, page, token);
    }

    private async Task<string?> CustomerCountyAsync(Guid memberId, string? memberArea, CancellationToken token) =>
        await db.SavedAddresses.AsNoTracking()
            .Where(address => address.MemberId == memberId && address.Role == CommerceRole.Customer)
            .Select(address => address.County)
            .SingleOrDefaultAsync(token) ?? CustomerNews.CountyOf(memberArea);

    private async Task<PurchaseOverview> ShowPurchasesAsync(Guid memberId, bool includeSales, CancellationToken token)
    {
        Guid? businessId = includeSales ? (await commerce.FindBusinessAsync(memberId, token))?.Id : null;
        IQueryable<Order> relevant = db.Orders.AsNoTracking();
        if (!includeSales)
            relevant = relevant.Where(order => order.BuyerRole == CommerceRole.Customer);
        IQueryable<Order> bought = relevant.Where(order => order.BuyerId == memberId);
        IQueryable<Order> notLate = relevant.Where(
            order => order.BuyerId != memberId || order.Invoice.Status != InvoiceStatus.Overdue);

        // Each order is in one of these at most. They are apart because a single condition for all of them reads every order
        // of every member. Nobody can dispute an order before it is sent, so one that is placed never waits for an answer.
        IQueryable<WaitingOrder> pending =
            Waiting(bought.Where(order => order.Invoice.Status == InvoiceStatus.Overdue), OrderTask.Pay)
                .Concat(Waiting(
                    notLate.Where(order => (order.BuyerId == memberId || order.BusinessId == businessId) &&
                                           order.Dispute != null && order.Dispute.ClosedAtUtc == null &&
                                           order.Dispute.Messages.OrderByDescending(message => message.SentAtUtc).First()
                                               .IsFromBuyer != (order.BuyerId == memberId)),
                    OrderTask.Answer))
                .Concat(Waiting(
                    notLate.Where(order => order.BusinessId == businessId && order.Status == OrderStatus.Placed), OrderTask.Send))
                .Concat(Waiting(
                    bought.Where(order => order.Status == OrderStatus.Delivered && order.Invoice.Status != InvoiceStatus.Overdue &&
                                          (order.Dispute == null || order.Dispute.ClosedAtUtc != null)),
                    OrderTask.Confirm));
        var urgent = await pending.OrderBy(found => found.Task).ThenBy(found => found.PlacedAtUtc)
            .ThenBy(found => found.Number).Take(PendingLimit + 1)
            .Select(found => new { found.Id, found.Task }).ToArrayAsync(token);
        int count = urgent.Length;
        if (count > PendingLimit)
        {
            urgent = urgent[..PendingLimit];
            count = await pending.CountAsync(token);
        }
        Guid[] ids = [.. urgent.Select(found => found.Id)];
        Dictionary<Guid, OrderSummary> orders = ids.Length == 0 ? []
            : await db.Orders.AsNoTracking().Where(order => ids.Contains(order.Id))
            .Select(Orders.Summarize(memberId)).ToDictionaryAsync(order => order.Id, token);

        OrderSummary? sent = await relevant
            .Where(order => order.BuyerId == memberId && order.Status == OrderStatus.Dispatched)
            .OrderByDescending(order => order.Steps.Where(step => step.Status == OrderStatus.Dispatched).Max(step => step.AtUtc))
            .ThenByDescending(order => order.Number)
            .Select(Orders.Summarize(memberId)).FirstOrDefaultAsync(token);
        return new PurchaseOverview(
            count, [.. urgent.Select(found => new PendingOrder(found.Task, orders[found.Id]))], sent);
    }

    private static IQueryable<WaitingOrder> Waiting(IQueryable<Order> orders, OrderTask task) => orders.Select(
        order => new WaitingOrder { Id = order.Id, Number = order.Number, PlacedAtUtc = order.PlacedAtUtc, Task = task });

    private sealed class WaitingOrder
    {
        public Guid Id { get; init; }
        public long Number { get; init; }
        public DateTimeOffset PlacedAtUtc { get; init; }
        public OrderTask Task { get; init; }
    }

    /// <summary>Wholesalers that have something for sale now, the best rated first.</summary>
    public async Task<SuggestedWholesalers> SuggestWholesalersAsync(Guid memberId, CommerceRole role, CancellationToken token)
    {
        Guid? ownId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        string? county = await FindCountyAsync(memberId, role, ownId, token);
        var bought = await PurchasedProductsAsync(memberId, role, token);
        RetailerDiscovery discovery = await catalogue.FindRetailerDiscoveryAsync(memberId, county, bought, token);
        DashboardSellerSource[] sellers = [.. discovery.Wholesalers.Where(s => s.Id != ownId)];
        var scores = await ratings.SummarizeSellersAsync([.. sellers.Select(seller => seller.Id)], token);
        return new SuggestedWholesalers(county,
        [
            .. sellers.Select(seller => new SuggestedWholesaler(
                    seller.Id, seller.Name, seller.Place, seller.ProductCount,
                    scores.GetValueOrDefault((seller.Id, CommerceRole.Wholesaler))))
                .OrderByDescending(seller => seller.Rating?.Average).ThenByDescending(seller => seller.Products)
                .ThenBy(seller => seller.Name, StringComparer.OrdinalIgnoreCase).Take(WholesalerLimit)
        ], discovery.Browser.Categories, discovery.Browser.Frequent, discovery.Browser.Branches);
    }

    private Task<Dictionary<Guid, int>> PurchasedProductsAsync(Guid memberId, CommerceRole role, CancellationToken token) =>
        db.Orders.AsNoTracking()
            .Where(o => o.BuyerId == memberId && o.BuyerRole == role && o.Status != OrderStatus.Cancelled)
            .SelectMany(o => o.Lines).Where(line => line.WithdrawalId == null)
            .GroupBy(line => line.ProductId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, token);

    /// <returns>The county that they last had something delivered to, or else the one that their business is in.</returns>
    private async Task<string?> FindCountyAsync(Guid memberId, CommerceRole role, Guid? businessId, CancellationToken token)
    {
        if (await db.SavedAddresses.Where(address => address.MemberId == memberId && address.Role == role)
                .Select(address => address.County).SingleOrDefaultAsync(token) is { } saved)
            return saved;
        return businessId is { } id && (await commerce.VisibleSellersAsync([id], token)).FirstOrDefault() is { } business
            ? DeliveryEndpoints.SplitPlace(business.Place).County
            : null;
    }
}
