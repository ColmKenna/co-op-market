using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record CategoryBranch(Guid Id, string Name, DashboardCategory[] Children);

internal sealed record HomeCategories(DashboardCategory[] Categories, DashboardCategory[] Frequent, CategoryBranch[] Branches);

internal static class CategoryHistory
{
    // One counter per buyer, role and category. Concurrent first visits must create just one row.
    internal static Task RecordAsync(CatalogueDbContext db, Guid memberId, CommerceRole role, Guid categoryId,
        CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            MERGE [catalogue].[CategoryVisits] WITH (HOLDLOCK) AS target
            USING (VALUES ({memberId}, {(int)role}, {categoryId})) AS visit (MemberId, Role, CategoryId)
            ON target.MemberId = visit.MemberId AND target.Role = visit.Role AND target.CategoryId = visit.CategoryId
            WHEN MATCHED THEN UPDATE SET Visits = target.Visits + 1
            WHEN NOT MATCHED THEN INSERT (MemberId, Role, CategoryId, Visits)
                VALUES (visit.MemberId, visit.Role, visit.CategoryId, 1);
            """, token);

    // Rank globally without exposing individual buyers or their visit counts.
    internal static async Task<Dictionary<Guid, int>> RankRootsAsync(
        CatalogueDbContext db, BuyerCatalogue.CategoryPath[] paths, CancellationToken token)
    {
        var visits = await db.CategoryVisits.AsNoTracking().GroupBy(v => v.CategoryId)
            .Select(g => new { g.Key, Total = g.Sum(v => v.Visits) })
            .ToDictionaryAsync(v => v.Key, v => v.Total, token);
        return paths.GroupBy(path => path.Chain[0])
            .OrderByDescending(group => group.Sum(path => visits.GetValueOrDefault(path.Id)))
            .ThenBy(group => group.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select((group, index) => (group.Key.Id, Rank: index + 1))
            .ToDictionary(row => row.Id, row => row.Rank);
    }

    internal static async Task<HomeCategories> ReadAsync(CatalogueDbContext db, BuyerCatalogue.BrowseData browse,
        Guid memberId, CommerceRole role, Dictionary<Guid, int> purchases, CancellationToken token)
    {
        if (browse.Counts.Count == 0)
            return new HomeCategories([], [], []);

        var scores = await db.CategoryVisits.AsNoTracking().Where(v => v.MemberId == memberId && v.Role == role)
            .Select(v => new { v.CategoryId, v.Visits }).ToDictionaryAsync(v => v.CategoryId, v => v.Visits, token);
        if (purchases.Count > 0)
        {
            Guid[] ids = [.. purchases.Keys];
            var bought = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.CategoryId }).ToArrayAsync(token);
            foreach (var product in bought)
                scores[product.CategoryId] = scores.GetValueOrDefault(product.CategoryId) + purchases[product.Id];
        }

        // Ancestors are useful for browsing, but only count categories the buyer actually visited or bought from.
        DashboardCategory[] categories =
        [
            .. browse.Categories.Values.Where(c => c.ParentId is null && browse.Counts.ContainsKey(c.Id))
                .Select(c => new DashboardCategory(c.Id, c.Name, browse.Counts[c.Id]))
                .OrderByDescending(c => c.ProductCount).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        ];
        DashboardCategory[] frequent =
        [
            .. scores.Where(s => browse.Counts.ContainsKey(s.Key))
                .OrderByDescending(s => s.Value).ThenBy(s => browse.Categories[s.Key].Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Key).Take(5)
                .Select(s => new DashboardCategory(s.Key, browse.Categories[s.Key].Name, browse.Counts[s.Key]))
        ];
        // Each visible edge is sent once, even when a frequent category is also in the full browser.
        CategoryBranch[] branches =
        [
            .. browse.Categories.Values.Where(c => c.ParentId != null && browse.Counts.ContainsKey(c.Id))
                .GroupBy(c => c.ParentId!.Value)
                .Select(g => new CategoryBranch(g.Key, browse.Categories[g.Key].Name,
                [
                    .. g.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(c => new DashboardCategory(c.Id, c.Name, browse.Counts[c.Id]))
                ]))
        ];
        return new HomeCategories(categories, frequent, branches);
    }
}
