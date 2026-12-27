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

internal sealed class OrderingData(OrderingDbContext db, ICommerceDirectory commerce) : IMemberDataSource, IOrderingDirectory
{
    public async Task EraseAsync(Guid memberId, CancellationToken token)
    {
        await db.Carts.Where(cart => cart.MemberId == memberId).ExecuteDeleteAsync(token);
        // Their products are about to go for good, and the names are theirs.
        if (await commerce.FindBusinessAsync(memberId, token) is { } business)
            await db.CartLines.Where(line => line.BusinessId == business.Id).ExecuteDeleteAsync(token);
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
        return PendingExportSections.Ready([new ExportSection("carts", "Your carts", carts)]);
    }
}
