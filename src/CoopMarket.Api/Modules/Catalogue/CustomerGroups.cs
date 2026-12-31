using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record GroupAction(Guid Id, string Name, string Action, DateOnly? DueOn);

internal sealed record CustomerGroups(int PendingCount, GroupAction[] Pending, BuyingGroupSummary[] Suggested)
{
    internal static async Task<CustomerGroups> ReadAsync(CatalogueDbContext db, Guid memberId, string? county,
        BuyerCatalogue.BrowseData browse, DateOnly today, CancellationToken token)
    {
        const int limit = 10;
        var pending = db.BuyingGroupMembers.AsNoTracking()
            .Where(m => m.MemberId == memberId && m.PendingAction != null &&
                (m.Group.Status == BuyingGroupStatus.Negotiating || m.Group.Status == BuyingGroupStatus.Committed ||
                 (m.Group.Status == BuyingGroupStatus.Forming && m.Group.Deadline >= today)));
        var actions = await pending.OrderBy(m => m.PendingAction).ThenBy(m => m.ActionDueOn ?? DateOnly.MaxValue)
            .ThenBy(m => m.GroupId).Take(limit + 1)
            .Select(m => new GroupAction(m.GroupId, m.Group.Name, m.PendingAction!.Value.ToString(), m.ActionDueOn))
            .ToArrayAsync(token);
        int count = actions.Length;
        if (count > limit)
        {
            actions = actions[..limit];
            count = await pending.CountAsync(token);
        }
        if (browse.Counts.Count == 0)
            return new CustomerGroups(count, actions, []);

        Guid[] categories = [.. browse.Counts.Keys];
        var available = BuyerCatalogue.FromSellers(
            BuyerCatalogue.VisibleForRole(db, CommerceRole.Customer), browse.Sellers.Values);
        var open = BuyingGroupEndpoints.OpenGroups(db, today)
            .Where(g => !g.Members.Any(m => m.MemberId == memberId))
            .Where(g => county == null || g.Scope == county || g.Scope == "Nationwide")
            .Where(g => g.ProductId == null ? categories.Contains(g.CategoryId) : available.Any(p => p.Id == g.ProductId))
            .OrderByDescending(g => g.Scope == county).ThenBy(g => g.Deadline).ThenBy(g => g.Id).Take(5);
        var suggestions = await BuyingGroupEndpoints.Summarize(open, memberId).ToArrayAsync(token);
        return new CustomerGroups(count, actions, suggestions);
    }
}
