using System.Linq.Expressions;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal static class OrderQueries
{
    /// <summary>With everything that an order page or an invoice shows. Only for reading.</summary>
    public static IQueryable<Order> WithInvoice(this IQueryable<Order> orders) =>
        orders.AsNoTracking().Include(order => order.Invoice).Include(order => order.Vats).Include(order => order.Lines).AsSplitQuery();
}

internal sealed class Orders(OrderingDbContext db, ICommerceDirectory commerce, TimeProvider clock)
{
    /// <summary>
    ///     How long orders and invoices stay after the buyer or the seller deleted their account. Tax law asks for 6 years,
    ///     and nothing is left unpaid or unfinished by then.
    /// </summary>
    private const int YearsKept = 6;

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

    /// <returns>The orders, bought or sold, that are still open or not paid for.</returns>
    public async Task<OrderSummary[]> FindUnfinishedAsync(Guid memberId, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        return await db.Orders
            .Where(order => (order.BuyerId == memberId || order.BusinessId == businessId) &&
                            (order.Status == OrderStatus.Placed || order.Invoice.Status == InvoiceStatus.Unpaid))
            .OrderBy(order => order.PlacedAtUtc).ThenBy(order => order.Number)
            .Select(Summarize(memberId)).ToArrayAsync(token);
    }

    public async Task ForgetAsync(CancellationToken token)
    {
        DateTimeOffset cutoff = clock.GetUtcNow().AddYears(-YearsKept);
        await db.Orders.Where(order => order.BuyerLeftAtUtc < cutoff || order.SellerLeftAtUtc < cutoff).ExecuteDeleteAsync(token);
    }
}
