using System.Globalization;
using System.Linq.Expressions;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal static class OrderQueries
{
    /// <summary>With everything that an order page or an invoice shows. Only for reading.</summary>
    public static IQueryable<Order> WithInvoice(this IQueryable<Order> orders) =>
        orders.AsNoTracking().Include(order => order.Invoice).Include(order => order.Vats).Include(order => order.Lines)
            .Include(order => order.Steps).AsSplitQuery();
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
            order.Total, order.PlacedAtUtc, order.Status, order.Invoice.Status, order.Invoice.DueOn);

    /// <returns>An order that this member bought or sold. Nobody else learns that it exists.</returns>
    public async Task<Order?> FindAsync(Guid id, Guid memberId, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        return await db.Orders.WithInvoice().SingleOrDefaultAsync(
            order => order.Id == id && (order.BuyerId == memberId || order.BusinessId == businessId), token);
    }

    /// <summary>The orders that this member placed or received, the newest first.</summary>
    public async Task<(IReadOnlyList<OrderSummary> Orders, bool HasMore)> ListAsync(
        Guid memberId, OrderFilter filter, int page, CancellationToken token)
    {
        IQueryable<Order> orders;
        if (filter.IsReceived)
        {
            if (await commerce.FindBusinessAsync(memberId, token) is not { } business)
                return ([], false);
            orders = db.Orders.Where(order => order.BusinessId == business.Id);
        }
        else
        {
            orders = db.Orders.Where(order => order.BuyerId == memberId);
        }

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

        return await orders.OrderByDescending(order => order.PlacedAtUtc).ThenByDescending(order => order.Number)
            .Select(Summarize(memberId)).ToOffsetPageAsync(page, PageSize, token);
    }

    /// <returns>The orders, bought or sold, that are still open or not paid for.</returns>
    public async Task<OrderSummary[]> FindUnfinishedAsync(Guid memberId, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        return await db.Orders
            .Where(order => (order.BuyerId == memberId || order.BusinessId == businessId) &&
                            (order.Status == OrderStatus.Placed || order.Status == OrderStatus.Processing ||
                             order.Status == OrderStatus.Dispatched || order.Invoice.Status == InvoiceStatus.Unpaid))
            .OrderBy(order => order.PlacedAtUtc).ThenBy(order => order.Number)
            .Select(Summarize(memberId)).ToArrayAsync(token);
    }

    public async Task ForgetAsync(CancellationToken token)
    {
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-YearsKept);
        await db.Orders.Where(order => order.BuyerLeftAtUtc < cutoff || order.SellerLeftAtUtc < cutoff).ExecuteDeleteAsync(token);
    }
}
