using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record GroupAction(Guid Id, string Name, string Action, DateOnly? DueOn);

internal sealed record GroupInitiationPrompt(
    Guid CategoryId,
    string CategoryName,
    string Scope,
    int InterestedBuyers,
    string Reason);

internal sealed record CustomerGroups(
    int PendingCount,
    GroupAction[] Pending,
    BuyingGroupSummary[] Suggested,
    GroupInitiationPrompt? InitiationPrompt = null)
{
    internal const int InteractionThreshold = 3;

    internal static async Task<CustomerGroups> ReadAsync(
        CatalogueDbContext db,
        Guid memberId,
        string? county,
        BuyerCatalogue.BrowseData browse,
        Dictionary<Guid, int> purchases,
        DateOnly today,
        CancellationToken token)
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
            return new CustomerGroups(count, actions, [], null);

        if (county is not null)
        {
            await db.CategoryVisits
                .Where(v => v.MemberId == memberId && v.Role == CommerceRole.Customer && v.County != county)
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.County, county), token);
        }

        Dictionary<Guid, long> visits = await db.CategoryVisits.AsNoTracking()
            .Where(v => v.MemberId == memberId && v.Role == CommerceRole.Customer)
            .ToDictionaryAsync(v => v.CategoryId, v => v.Visits, token);

        Dictionary<Guid, long> purchaseCounts = [];
        if (purchases.Count > 0)
        {
            Guid[] productIds = [.. purchases.Keys];
            var bought = await db.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.CategoryId })
                .ToArrayAsync(token);
            foreach (var product in bought)
                purchaseCounts[product.CategoryId] = purchaseCounts.GetValueOrDefault(product.CategoryId) + purchases[product.Id];
        }

        long totalInteractions = visits.Values.Sum() + purchaseCounts.Values.Sum();
        if (totalInteractions < InteractionThreshold)
            return new CustomerGroups(count, actions, [], null);

        HashSet<Guid> interacted = [.. visits.Keys, .. purchaseCounts.Keys];
        HashSet<Guid> expanded = ExpandCategories(interacted, browse.Categories);

        Guid[] dismissedIds = await db.DismissedGroupSuggestions.AsNoTracking()
            .Where(d => d.MemberId == memberId)
            .Select(d => d.GroupId)
            .ToArrayAsync(token);

        Guid[] browseCategories = [.. browse.Counts.Keys];
        var available = BuyerCatalogue.FromSellers(
            BuyerCatalogue.VisibleForRole(db, CommerceRole.Customer), browse.Sellers.Values);
        var open = BuyingGroupEndpoints.OpenGroups(db, today)
            .Where(g => !g.Members.Any(m => m.MemberId == memberId))
            .Where(g => !dismissedIds.Contains(g.Id))
            .Where(g => county == null || g.Scope == county || g.Scope == "Nationwide")
            .Where(g => expanded.Contains(g.CategoryId))
            .Where(g => g.ProductId == null ? browseCategories.Contains(g.CategoryId) : available.Any(p => p.Id == g.ProductId))
            .OrderByDescending(g => g.Scope == county).ThenBy(g => g.Deadline).ThenBy(g => g.Id)
            .Take(5);
        BuyingGroupSummary[] rawSuggestions = await BuyingGroupEndpoints.Summarize(open, memberId).ToArrayAsync(token);
        BuyingGroupSummary[] suggestions = [.. rawSuggestions.Select(group =>
            group with { MatchReason = DescribeMatch(group, purchaseCounts, browse.Categories, county) })];

        GroupInitiationPrompt? initiationPrompt = await FindInitiationPromptAsync(
            db, memberId, county, visits, purchaseCounts, browse.Categories, today, token);

        return new CustomerGroups(count, actions, suggestions, initiationPrompt);
    }

    private static HashSet<Guid> ExpandCategories(
        IEnumerable<Guid> seed, IReadOnlyDictionary<Guid, Category> categories)
    {
        HashSet<Guid> expanded = [];
        foreach (Guid id in seed)
        {
            if (!categories.TryGetValue(id, out Category? node))
                continue;
            foreach (Category ancestor in BuyerCatalogue.Ancestors(node, categories))
                expanded.Add(ancestor.Id);
            foreach (Category candidate in categories.Values)
            {
                if (BuyerCatalogue.Ancestors(candidate, categories).Any(a => a.Id == id))
                    expanded.Add(candidate.Id);
            }
        }
        return expanded;
    }

    private static string DescribeMatch(
        BuyingGroupSummary group,
        IReadOnlyDictionary<Guid, long> purchaseCounts,
        IReadOnlyDictionary<Guid, Category> categories,
        string? county)
    {
        string categoryName = categories.TryGetValue(group.CategoryId, out Category? category)
            ? category.Name
            : "this category";
        bool purchased = purchaseCounts.ContainsKey(group.CategoryId) ||
                         categories.Values.Any(c => purchaseCounts.ContainsKey(c.Id) &&
                             BuyerCatalogue.Ancestors(c, categories).Any(a => a.Id == group.CategoryId));
        string location = county is not null && group.Scope == county ? $" in Co. {county}" : "";
        return purchased
            ? $"Matches your recent purchases in {categoryName}{location}."
            : $"Based on your browsing in {categoryName}{location}.";
    }

    private static async Task<GroupInitiationPrompt?> FindInitiationPromptAsync(
        CatalogueDbContext db,
        Guid memberId,
        string? county,
        IReadOnlyDictionary<Guid, long> visits,
        IReadOnlyDictionary<Guid, long> purchaseCounts,
        IReadOnlyDictionary<Guid, Category> categories,
        DateOnly today,
        CancellationToken token)
    {
        Guid[] rankedCategories =
        [
            .. visits.Keys.Union(purchaseCounts.Keys)
                .Where(categories.ContainsKey)
                .OrderByDescending(id => visits.GetValueOrDefault(id) + purchaseCounts.GetValueOrDefault(id))
                .ThenBy(id => categories[id].Name, StringComparer.OrdinalIgnoreCase)
        ];
        if (rankedCategories.Length == 0)
            return null;

        Guid[] coveredCategories = await BuyingGroupEndpoints.OpenGroups(db, today)
            .Where(g => county == null || g.Scope == county || g.Scope == "Nationwide")
            .Where(g => rankedCategories.Contains(g.CategoryId))
            .Select(g => g.CategoryId)
            .Distinct()
            .ToArrayAsync(token);
        HashSet<Guid> covered = [.. coveredCategories];
        Guid[] uncovered = [.. rankedCategories.Where(id => !covered.Contains(id))];
        if (uncovered.Length == 0)
            return null;

        Dictionary<Guid, int> peerCounts = await db.CategoryVisits.AsNoTracking()
            .Where(v => v.MemberId != memberId &&
                        v.Role == CommerceRole.Customer &&
                        uncovered.Contains(v.CategoryId) &&
                        (county == null || v.County == county))
            .GroupBy(v => v.CategoryId)
            .Select(g => new { g.Key, Buyers = g.Select(v => v.MemberId).Distinct().Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Buyers, token);

        foreach (Guid categoryId in uncovered)
        {
            if (peerCounts.TryGetValue(categoryId, out int otherBuyers) && otherBuyers >= 1)
            {
                string categoryName = categories[categoryId].Name;
                string scope = county ?? "Nationwide";
                string where = county is not null ? $"in Co. {county} " : "";
                string buyerWord = otherBuyers == 1 ? "buyer" : "buyers";
                return new GroupInitiationPrompt(
                    categoryId,
                    categoryName,
                    scope,
                    otherBuyers + 1,
                    $"You and {otherBuyers} other {buyerWord} {where}have been browsing {categoryName}. Start a buying group to pool orders.");
            }
        }
        return null;
    }
}
