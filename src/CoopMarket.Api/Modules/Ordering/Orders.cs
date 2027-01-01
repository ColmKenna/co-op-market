using System.Globalization;
using System.Linq.Expressions;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal enum OrderChange { Progress, Dispatch, Cancellation, Payment, Credit, Receipt, Message, Withdrawal }

internal enum OrderJob { Reminder, Completion, Dispute }

internal static class OrderQueries
{
    /// <summary>Take the same update lock as an interactive change, then read only the required references.</summary>
    internal static async Task<Order?> LockForJobAsync(
        this OrderingDbContext db, Guid id, OrderJob job, CancellationToken token)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM [ordering].[Orders] WITH (UPDLOCK) WHERE [Id] = {id}", token);
        IQueryable<Order> query = db.Orders;
        if (job is OrderJob.Reminder or OrderJob.Dispute)
            query = query.Include(order => order.Invoice);
        if (job is OrderJob.Completion or OrderJob.Dispute)
            query = query.Include(order => order.Dispute);
        if (job == OrderJob.Completion)
            query = query.Where(order => order.Status == OrderStatus.Delivered);
        return await query.SingleOrDefaultAsync(order => order.Id == id, token);
    }

    /// <summary>Order details, including the credit note summaries but not their VAT breakdown.</summary>
    public static IQueryable<Order> WithInvoice(this IQueryable<Order> orders) =>
        orders.AsNoTracking().Include(order => order.Invoice).Include(order => order.Vats).Include(order => order.Lines)
            .Include(order => order.Steps).Include(order => order.Withdrawals).Include(order => order.Dispute)
            .ThenInclude(dispute => dispute!.Messages).Include(order => order.Payments).Include(order => order.CreditNotes)
            .AsSplitQuery();

    /// <summary>
    ///     Finds an order to change it, with only the data the operation needs. Two windows, or a button pressed twice, wait for each other
    ///     here until the caller's transaction ends.
    /// </summary>
    public static async Task<Order?> LockOrderAsync(
        this OrderingDbContext db, Guid id, Expression<Func<Order, bool>> isAllowed, OrderChange change, CancellationToken token)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM [ordering].[Orders] WITH (UPDLOCK) WHERE [Id] = {id}", token);
        IQueryable<Order> query = db.Orders.Include(order => order.Invoice);
        if (change is OrderChange.Dispatch or OrderChange.Cancellation or OrderChange.Withdrawal)
            query = query.Include(order => order.Lines);
        if (change is OrderChange.Credit or OrderChange.Cancellation or OrderChange.Withdrawal)
            query = query.Include(order => order.Vats).Include(order => order.CreditNotes).ThenInclude(note => note.Vats);
        query = change switch
        {
            OrderChange.Payment => query.Include(order => order.Payments),
            OrderChange.Withdrawal => query.Include(order => order.Withdrawals),
            OrderChange.Receipt => query.Include(order => order.Dispute),
            OrderChange.Message => query.Include(order => order.Dispute).ThenInclude(dispute => dispute!.Messages),
            _ => query
        };
        return await query.AsSplitQuery().Where(isAllowed).SingleOrDefaultAsync(order => order.Id == id, token);
    }
}

/// <param name="IsReceived">Whether to list what the member sold, instead of what they bought.</param>
/// <param name="Search">An order number, or a part of the other side's name.</param>
/// <param name="From">The first day in Ireland.</param>
/// <param name="To">The last day in Ireland.</param>
internal sealed record OrderFilter(
    bool IsReceived, string? Search, OrderStatus? Status, InvoiceStatus? Invoice, DateOnly? From, DateOnly? To);

internal sealed class Orders(OrderingDbContext db, ICommerceDirectory commerce, TimeProvider clock)
{
    /// <summary>
    ///     How long orders and invoices stay after the buyer or the seller deleted their account. Tax law asks for 6 years,
    ///     and nothing is left unpaid or unfinished by then.
    /// </summary>
    private const int YearsKept = 6;

    public const int PageSize = 25;

    public static Expression<Func<Order, OrderSummary>> Summarize(Guid memberId) =>
        order => new OrderSummary(
            order.Id, order.Number, order.BuyerId == memberId, order.BuyerId == memberId ? order.Seller.Name : order.Buyer.Name,
            order.Total, order.PlacedAtUtc, order.Status, order.Invoice.Status, order.Invoice.LateAfter,
            order.Invoice.IsDisputed, order.GroupOrderId != null, order.GroupOrderId, order.GroupName);

    /// <returns>An order that this member bought or sold. Nobody else learns that it exists.</returns>
    public Task<Order?> FindAsync(Guid id, Guid memberId, CancellationToken token) =>
        FindVisibleAsync(db.Orders.WithInvoice(), id, memberId, token);

    public Task<Order?> FindDocumentAsync(Guid id, Guid memberId, Guid? noteId, CancellationToken token)
    {
        IQueryable<Order> query = db.Orders.AsNoTracking().Include(order => order.Invoice);
        query = noteId is { } note
            ? query.Include(order => order.CreditNotes.Where(n => n.Id == note)).ThenInclude(n => n.Vats)
            : query.Include(order => order.Lines).Include(order => order.Vats);
        return FindVisibleAsync(query.AsSplitQuery(), id, memberId, token);
    }

    private async Task<Order?> FindVisibleAsync(IQueryable<Order> query, Guid id, Guid memberId, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        return await query.SingleOrDefaultAsync(
            order => order.Id == id && (order.BuyerId == memberId || order.BusinessId == businessId), token);
    }

    /// <summary>The orders that this member placed or received, the newest first.</summary>
    public async Task<(IReadOnlyList<OrderSummary> Orders, bool HasMore, Dictionary<InvoiceStatus, int> Counts)> ListAsync(
        Guid memberId, OrderFilter filter, int page, CancellationToken token)
    {
        IQueryable<Order> orders;
        IQueryable<Invoice> invoices;
        if (filter.IsReceived)
        {
            if (await commerce.FindBusinessAsync(memberId, token) is not { } business)
                return ([], false, []);
            orders = db.Orders.Where(order => order.BusinessId == business.Id);
            invoices = db.Invoices.Where(invoice => invoice.BusinessId == business.Id);
        }
        else
        {
            orders = db.Orders.Where(order => order.BuyerId == memberId);
            invoices = db.Invoices.Where(invoice => invoice.BuyerId == memberId);
        }

        orders = ApplyFilters(orders, filter);
        var (items, hasMore) = await orders.OrderByDescending(order => order.PlacedAtUtc).ThenByDescending(order => order.Number)
            .Select(Summarize(memberId)).ToOffsetPageAsync(page, PageSize, token);

        // Status tabs count all invoices, independently of the current order filters.
        var counts = await invoices.GroupBy(invoice => invoice.Status).Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, token);
        return (items, hasMore, counts);
    }

    private static IQueryable<Order> ApplyFilters(IQueryable<Order> orders, OrderFilter filter)
    {
        if (filter.Search is { } search)
        {
            long? number = long.TryParse(search, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) ? parsed : null;
            orders = filter.IsReceived
                ? orders.Where(order => order.Number == number || order.Buyer.Name.Contains(search))
                : orders.Where(order => order.Number == number || order.Seller.Name.Contains(search));
        }

        if (filter.Status is { } status)
            orders = orders.Where(order => order.Status == status);
        if (filter.Invoice is { } invoice)
            orders = orders.Where(order => order.Invoice.Status == invoice);
        if (filter.From is { } from)
        {
            DateTimeOffset start = Ireland.StartOf(from);
            orders = orders.Where(order => order.PlacedAtUtc >= start);
        }

        if (filter.To is { } to)
        {
            DateTimeOffset end = Ireland.StartOf(to.AddDays(1));
            orders = orders.Where(order => order.PlacedAtUtc < end);
        }

        return orders;
    }

    /// <returns>
    ///     The orders, bought or sold, that are still open or not paid for. For a seller, also those that a private customer
    ///     can still change their mind about.
    /// </returns>
    public async Task<OrderSummary[]> FindUnfinishedAsync(Guid memberId, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        DateOnly firstDay = Ireland.Today(clock).AddDays(-Order.DaysAfterDelivery);
        return await db.Orders
            .Where(order => (order.BuyerId == memberId || order.BusinessId == businessId) &&
                            (order.Status == OrderStatus.Placed || order.Status == OrderStatus.Processing ||
                             order.Status == OrderStatus.Dispatched || order.Status == OrderStatus.Delivered ||
                             (order.BusinessId == businessId && order.BuyerRole == CommerceRole.Customer &&
                              order.Status == OrderStatus.Completed && order.DeliveredOn >= firstDay) || Data.Invoice.OpenStatuses.Contains(order.Invoice.Status)))
            .OrderBy(order => order.PlacedAtUtc).ThenBy(order => order.Number)
            .Select(Summarize(memberId)).ToArrayAsync(token);
    }

    public async Task ForgetAsync(CancellationToken token)
    {
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-YearsKept);
        await db.Orders.Where(order => order.BuyerLeftAtUtc < cutoff || order.SellerLeftAtUtc < cutoff).ExecuteDeleteAsync(token);
    }
}
