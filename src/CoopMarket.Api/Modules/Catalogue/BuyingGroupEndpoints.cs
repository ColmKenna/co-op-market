using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record CreateGroupInput(string? Name, Guid? CategoryId, Guid? ProductId, int? TargetSize,
    string? Scope, DateOnly? Deadline)
{
    internal Dictionary<string, string[]> Validate(DateOnly today)
    {
        Dictionary<string, string[]> errors = [];
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > BuyingGroup.NameLimit)
            errors["name"] = [$"Enter a group name of up to {BuyingGroup.NameLimit} characters."];
        if (CategoryId.HasValue == ProductId.HasValue)
            errors["focus"] = ["Choose one product or one category."];
        if (TargetSize is null or < 2)
            errors["targetSize"] = ["Choose a target of at least 2 members."];
        if (Scope != "Nationwide" && (Scope is null || !DeliveryEndpoints.Counties.Contains(Scope)))
            errors["scope"] = ["Choose a county or Nationwide."];
        if (Deadline is null || Deadline < today.AddDays(3) || Deadline > today.AddDays(90))
            errors["deadline"] = ["Choose a recruitment deadline from 3 to 90 days from today."];
        return errors;
    }
}

internal sealed record BuyingGroupSummary(Guid Id, string Name, string Focus, Guid CategoryId, Guid? ProductId,
    int TargetSize, int MemberCount, string Scope, DateOnly Deadline, string Status, bool IsOrganiser, bool IsMember);

internal sealed record GroupMessageInput(string? Text);

internal static class BuyingGroupEndpoints
{
    internal static void Map(IEndpointRouteBuilder app)
    {
        var groups = app.MapGroup("/api/v1/buying-groups")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Customer)
            .WithTags(CatalogueModule.Name);
        groups.MapGet("/", ListAsync);
        groups.MapPost("/", CreateAsync);
        groups.MapGet("/{id:guid}", ShowAsync);
        groups.MapPost("/{id:guid}/join", JoinAsync);
        groups.MapPost("/{id:guid}/messages", PostMessageAsync);
        groups.MapPut("/{id:guid}/preferences/{productId:guid}", SetPreferenceAsync);
    }

    internal static IQueryable<BuyingGroupSummary> Summarize(IQueryable<BuyingGroup> groups, Guid memberId) =>
        groups.Select(g => new BuyingGroupSummary(g.Id, g.Name, g.Focus, g.CategoryId, g.ProductId,
            g.TargetSize, g.Members.Count, g.Scope, g.Deadline, g.Status.ToString(),
            g.OrganiserId == memberId, g.Members.Any(m => m.MemberId == memberId)));

    internal static IQueryable<BuyingGroup> OpenGroups(CatalogueDbContext db, DateOnly today) =>
        db.BuyingGroups.AsNoTracking().Where(g => g.Status == BuyingGroupStatus.Forming && g.Deadline >= today);

    private static async Task<IResult> ListAsync(bool? mine, int? page, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (PageNumberValidation.Validate(page) is { } error)
            return error;
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        var groups = mine == true
            ? db.BuyingGroups.AsNoTracking().Where(g => g.Members.Any(m => m.MemberId == member.Id))
            : OpenGroups(db, Ireland.Today(clock));
        var (items, hasMore) = await Summarize(groups.OrderBy(g => g.Deadline).ThenBy(g => g.Id), member.Id)
            .ToOffsetPageAsync(page ?? 1, 20, token);
        return Results.Ok(new { Items = items, HasMore = hasMore });
    }

    private static async Task<IResult> ShowAsync(Guid id, long? before, ClaimsPrincipal user, IMemberDirectory members, MemberProfiles profiles,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        var group = await Summarize(db.BuyingGroups.AsNoTracking().Where(g => g.Id == id), member.Id)
            .SingleOrDefaultAsync(token);
        if (group is null)
            return Results.NotFound();
        var membership = group.IsMember ? await db.BuyingGroupMembers.AsNoTracking()
            .Where(m => m.GroupId == id && m.MemberId == member.Id)
            .Select(m => new { m.Group.OrganiserId, m.PreferredProducts, m.PendingAction, m.ActionDueOn })
            .SingleOrDefaultAsync(token) : null;
        return Results.Ok(new
        {
            Group = group,
            Feed = membership is null ? null : await GroupFeed.ReadAsync(db, profiles, id, membership.OrganiserId, before, token),
            Open = group.Status == nameof(BuyingGroupStatus.Forming) && group.Deadline >= Ireland.Today(clock),
            PreferredProducts = membership?.PreferredProducts ?? [],
            PendingAction = membership?.PendingAction?.ToString(),
            membership?.ActionDueOn
        });
    }

    private static async Task<IResult> CreateAsync(CreateGroupInput input, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, BuyerSellers sellers, CategoryTreeCache tree, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (input.Validate(Ireland.Today(clock)) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);

        var focus = await ResolveFocusAsync(input, db, sellers, tree, member.Id, token);
        if (focus is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["focus"] = ["Choose an available category or product."] });

        var group = new BuyingGroup
        {
            Id = Guid.NewGuid(), OrganiserId = member.Id, Name = input.Name!.Trim(), Focus = focus.Value.Name,
            CategoryId = focus.Value.CategoryId, ProductId = input.ProductId, TargetSize = input.TargetSize!.Value,
            Scope = input.Scope!, Deadline = input.Deadline!.Value, Status = BuyingGroupStatus.Forming,
            Members = { new BuyingGroupMember { MemberId = member.Id } }
        };
        db.BuyingGroups.Add(group);
        GroupFeed.Record(db, group.Id, "The group opened for recruitment.", clock);
        await db.SaveChangesAsync(token);
        return Results.Created($"/api/v1/buying-groups/{group.Id}", new { group.Id, Status = group.Status.ToString() });
    }

    private static async Task<(Guid CategoryId, string Name)?> ResolveFocusAsync(CreateGroupInput input,
        CatalogueDbContext db, BuyerSellers sellers, CategoryTreeCache tree, Guid memberId, CancellationToken token)
    {
        if (input.ProductId is { } productId)
            return await FindProductAsync(db, sellers, memberId, productId, token);
        var browse = await BuyerCatalogue.BrowseAsync(BuyerCatalogue.VisibleForRole(db, CommerceRole.Customer),
            db, sellers, tree, memberId, token);
        if (input.CategoryId is not { } id || !browse.Counts.ContainsKey(id))
            return null;
        return (id, BuyerCatalogue.PathOf(browse.Categories[id], browse.Categories));
    }

    private static async Task<(Guid CategoryId, string Name)?> FindProductAsync(CatalogueDbContext db,
        BuyerSellers sellers, Guid memberId, Guid id, CancellationToken token)
    {
        var product = await BuyerCatalogue.VisibleForRole(db, CommerceRole.Customer).Where(p => p.Id == id)
            .Select(p => new { p.Name, p.CategoryId, p.BusinessId, p.SellerRole }).SingleOrDefaultAsync(token);
        if (product is null || !(await sellers.FindAsync([product.BusinessId], memberId, token)).Any(s => s.Role == product.SellerRole))
            return null;
        return (product.CategoryId, product.Name);
    }

    private static async Task<IResult> PostMessageAsync(Guid id, GroupMessageInput input, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > BuyingGroupMessage.Limit)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["text"] = [$"Enter a message of up to {BuyingGroupMessage.Limit} characters."]
            });
        return await ChangeAsync(db, id, clock, async group =>
        {
            if (!await db.BuyingGroupMembers.AnyAsync(m => m.GroupId == id && m.MemberId == member.Id, token))
                return Results.Forbid();
            db.BuyingGroupMessages.Add(new BuyingGroupMessage
            {
                GroupId = id, AuthorId = member.Id, Text = input.Text.Trim(), SentAtUtc = clock.GetUtcNow()
            });
            return null;
        }, token, posting: true);
    }

    // Check lifecycle status under the same lock as the write.
    private static Task<IResult> ChangeAsync(CatalogueDbContext db, Guid id, TimeProvider clock,
        Func<BuyingGroup, Task<IResult?>> apply, CancellationToken token, bool posting = false) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {id}")
                .SingleOrDefaultAsync(token);
            if (group is null)
                return Results.NotFound();
            bool recruiting = group.Status == BuyingGroupStatus.Forming && group.Deadline >= Ireland.Today(clock);
            if (!recruiting && !(posting && group.Status is BuyingGroupStatus.Negotiating or BuyingGroupStatus.Committed))
                return Results.Conflict();
            if (await apply(group) is { } failure)
                return failure;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });

    private static async Task<IResult> JoinAsync(Guid id, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, AlertSender<CatalogueDbContext> alerts, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        var result = await ChangeAsync(db, id, clock, async group =>
        {
            var joined = db.BuyingGroupMembers.Where(m => m.GroupId == id);
            if (await joined.AnyAsync(m => m.MemberId == member.Id, token))
                return Results.NoContent();
            int count = await joined.CountAsync(token);
            if (count >= group.TargetSize)
                return Results.Conflict();
            db.BuyingGroupMembers.Add(new BuyingGroupMember { GroupId = id, MemberId = member.Id });
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = member.Id, Kind = AlertKind.BuyingGroupJoined, SubjectId = id,
                Title = group.Name, CreatedAtUtc = clock.GetUtcNow()
            });
            if (count + 1 == group.TargetSize)
            {
                group.Status = BuyingGroupStatus.Negotiating;
                GroupFeed.Record(db, id, "The membership target was reached. Negotiations have started.", clock);
            }
            return null;
        }, token);
        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    private static async Task<IResult> SetPreferenceAsync(Guid id, Guid productId, bool preferred, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, BuyerSellers sellers, CategoryTreeCache tree, TimeProvider clock,
        CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        return await ChangeAsync(db, id, clock, async group =>
        {
            var membership = await db.BuyingGroupMembers.SingleOrDefaultAsync(m => m.GroupId == id && m.MemberId == member.Id, token);
            if (membership is null)
                return Results.Forbid();
            if (group.ProductId.HasValue)
                return Results.Conflict();
            if (preferred)
            {
                if (await FindProductAsync(db, sellers, member.Id, productId, token) is not { } product)
                    return Results.NotFound();
                var categories = await tree.GetAsync(db, product.CategoryId, token);
                if (!BuyerCatalogue.Ancestors(categories[product.CategoryId], categories).Any(c => c.Id == group.CategoryId))
                    return Results.BadRequest();
                if (!membership.PreferredProducts.Contains(productId))
                    membership.PreferredProducts.Add(productId);
            }
            else
                membership.PreferredProducts.Remove(productId);
            return null;
        }, token);
    }
}
