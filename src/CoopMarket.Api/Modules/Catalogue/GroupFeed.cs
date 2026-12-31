using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record GroupPost(string Text, DateTimeOffset SentAtUtc, bool IsSystem, bool IsOrganiser, GroupAuthor? Author);

internal sealed record GroupFeed(GroupPost[] Posts, long? OlderThan)
{
    internal static void Record(CatalogueDbContext db, Guid id, string text, TimeProvider clock) =>
        db.BuyingGroupMessages.Add(new BuyingGroupMessage { GroupId = id, Text = text, SentAtUtc = clock.GetUtcNow() });

    internal static async Task<GroupFeed> ReadAsync(CatalogueDbContext db, MemberProfiles profiles, Guid id,
        Guid organiser, long? before, CancellationToken token)
    {
        const int size = 25;
        var query = db.BuyingGroupMessages.AsNoTracking().Where(m => m.GroupId == id);
        if (before.HasValue)
            query = query.Where(m => m.Id < before.Value);
        var page = await query.OrderByDescending(m => m.Id).Take(size + 1).ToListAsync(token);
        bool hasOlder = page.Count > size;
        if (hasOlder)
            page.RemoveAt(size);

        var ids = page.Where(m => m.AuthorId.HasValue).Select(m => m.AuthorId!.Value).Distinct().ToArray();
        var authors = await profiles.GroupAuthorsAsync(ids, token);
        return new GroupFeed(page.Select(m => new GroupPost(m.Text, m.SentAtUtc, m.AuthorId is null,
            m.AuthorId == organiser, m.AuthorId is { } author ? authors.GetValueOrDefault(author) : null)).ToArray(),
            hasOlder ? page[^1].Id : null);
    }
}
