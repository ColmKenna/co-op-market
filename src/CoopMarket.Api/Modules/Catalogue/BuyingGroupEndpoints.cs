using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record CreateGroupInput(
    string? Name,
    Guid? CategoryId,
    Guid? ProductId,
    int? TargetSize,
    string? Scope,
    DateOnly? Deadline,
    decimal? TargetPrice = null,
    int? Quantity = null)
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
        if (TargetPrice is { } price && !BulkPurchaseRequests.IsValidPrice(price))
            errors["targetPrice"] = ["Enter a positive euro target price with up to two decimal places."];
        if (Quantity is { } qty && qty is < 1 or > BulkPurchaseRequests.MaxQuantity)
            errors["quantity"] = [$"Enter a quantity from 1 to {BulkPurchaseRequests.MaxQuantity:N0}."];
        return errors;
    }
}

internal sealed record TriggerBulkRequestInput(bool Confirmed, decimal? TargetPrice = null);

internal sealed record ReopenBulkRequestInput(
    int? ExtendDays = null, decimal? TargetPrice = null, bool ClearTargetPrice = false);

internal sealed record BuyingGroupSummary(Guid Id, string Name, string Focus, Guid CategoryId, Guid? ProductId,
    int TargetSize, int MemberCount, string Scope, DateOnly Deadline, string Status, bool IsOrganiser, bool IsMember,
    decimal? TargetPrice = null, bool IsArchived = false, DateTimeOffset? ArchivedAtUtc = null,
    string? MatchReason = null);

internal sealed record GroupMessageInput(string? Text);

internal static class BuyingGroupEndpoints
{
    private static readonly IResult RetryWithSellers = Results.Empty;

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
        groups.MapPost("/{id:guid}/bulk-request", TriggerEarlyAsync);
        groups.MapPost("/{id:guid}/bulk-request/reopen", ReopenRequestAsync);
        groups.MapPost("/{id:guid}/dissolve", DissolveAsync);
        groups.MapPost("/{id:guid}/dismiss", DismissSuggestionAsync);
        groups.MapPost("/{id:guid}/voting/open", OpenVotingAsync);
        groups.MapPut("/{id:guid}/vote", VoteAsync);
        groups.MapPost("/{id:guid}/commit", ConfirmCommitmentAsync);
        groups.MapPost("/{id:guid}/shortfall-decision", GroupShortfallDecisionAsync);
        groups.MapPost("/{id:guid}/order/confirm-receipt", GroupOrderFulfilment.ConfirmReceiptAsync);
        groups.MapPost("/{id:guid}/order/dispute", GroupOrderFulfilment.RaiseDisputeAsync);
        groups.MapPost("/{id:guid}/messages", PostMessageAsync);
        groups.MapPut("/{id:guid}/preferences/{productId:guid}", SetPreferenceAsync);
    }

    internal static IQueryable<BuyingGroupSummary> Summarize(IQueryable<BuyingGroup> groups, Guid memberId) =>
        groups.Select(g => new BuyingGroupSummary(g.Id, g.Name, g.Focus, g.CategoryId, g.ProductId,
            g.TargetSize, g.Members.Count, g.Scope, g.Deadline, g.Status.ToString(),
            g.OrganiserId == memberId, g.Members.Any(m => m.MemberId == memberId), g.TargetPrice,
            g.ArchivedAtUtc != null, g.ArchivedAtUtc));

    internal static IQueryable<BuyingGroup> OpenGroups(CatalogueDbContext db, DateOnly today) =>
        db.BuyingGroups.AsNoTracking().Where(g => g.Status == BuyingGroupStatus.Forming && g.Deadline >= today);

    private static async Task<IResult> ListAsync(bool? mine, bool? archived, int? page, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (PageNumberValidation.Validate(page) is { } error)
            return error;
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        var groups = mine == true
            ? db.BuyingGroups.AsNoTracking()
                .Where(g => g.Members.Any(m => m.MemberId == member.Id) &&
                            (archived == true ? g.ArchivedAtUtc != null : g.ArchivedAtUtc == null))
            : OpenGroups(db, Ireland.Today(clock));
        var (items, hasMore) = await Summarize(groups.OrderBy(g => g.Deadline).ThenBy(g => g.Id), member.Id)
            .ToOffsetPageAsync(page ?? 1, 20, token);
        return Results.Ok(new { Items = items, HasMore = hasMore });
    }

    private static async Task<IResult> ShowAsync(Guid id, long? before, ClaimsPrincipal user, IMemberDirectory members, MemberProfiles profiles,
        CatalogueDbContext db, ICommerceDirectory commerce, IRatings ratings, IConfiguration configuration, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        var group = await Summarize(db.BuyingGroups.AsNoTracking().Where(g => g.Id == id), member.Id)
            .SingleOrDefaultAsync(token);
        if (group is null)
            return Results.NotFound();
        var membership = group.IsMember ? await db.BuyingGroupMembers.AsNoTracking()
            .Where(m => m.GroupId == id && m.MemberId == member.Id)
            .Select(m => new { m.Group.OrganiserId, m.Quantity, m.PreferredProducts, m.PendingAction, m.ActionDueOn })
            .SingleOrDefaultAsync(token) : null;
        BulkPurchaseRequestSummary? bulkRequest = membership is null ? null : await db.BulkPurchaseRequests.AsNoTracking()
            .Where(r => r.GroupId == id)
            .Select(r => new BulkPurchaseRequestSummary(
                r.Id,
                r.CombinedQuantity,
                r.MemberCount,
                r.Scope,
                r.TargetPrice,
                r.SentAtUtc,
                r.ResponseDeadline,
                r.Round,
                r.NoOffersPrompted,
                r.Targets.Count,
                r.Targets.Count(t => t.Status == BulkPurchaseTargetStatus.Pending),
                r.Targets.Count(t => t.Status == BulkPurchaseTargetStatus.Responded),
                r.Targets.Count(t => t.Status == BulkPurchaseTargetStatus.Declined),
                r.Targets.Count(t => t.Status == BulkPurchaseTargetStatus.NoResponse)))
            .SingleOrDefaultAsync(token);
        GroupOfferSummary[] offers = [];
        GroupVotingSummary? voting = null;
        GroupCommitmentSummary? commitment = null;
        MemberGroupOrderSummary? groupOrder = null;
        if (membership is not null && bulkRequest is not null)
        {
            var voteState = await db.BulkPurchaseRequests.AsNoTracking()
                .Where(r => r.Id == bulkRequest.Id)
                .Select(r => new
                {
                    r.VotingOpenedAtUtc,
                    r.VotingClosesAtUtc,
                    r.IsSingleOfferReview,
                    r.WinningOfferId,
                    r.VotingFinalisedAtUtc
                })
                .SingleAsync(token);
            var rawOffers = await db.SellerGroupOffers.AsNoTracking()
                .Where(o => o.RequestId == bulkRequest.Id)
                .OrderBy(o => o.UnitPrice)
                .ThenBy(o => o.Id)
                .ToArrayAsync(token);
            var myVote = await db.BuyingGroupOfferVotes.AsNoTracking()
                .Where(v => v.RequestId == bulkRequest.Id && v.MemberId == member.Id)
                .Select(v => new { v.OfferId, v.Accepted })
                .SingleOrDefaultAsync(token);
            bool votingOpen = voteState.VotingOpenedAtUtc is not null &&
                              voteState.VotingFinalisedAtUtc is null &&
                              voteState.VotingClosesAtUtc is { } closes &&
                              clock.GetUtcNow() < closes;
            bool showVotes = voteState.VotingFinalisedAtUtc is not null || group.IsOrganiser;
            Dictionary<Guid, int> liveCounts = [];
            if (showVotes && rawOffers.Length > 0 && voteState.VotingFinalisedAtUtc is null)
            {
                liveCounts = await db.BuyingGroupOfferVotes.AsNoTracking()
                    .Where(v => v.RequestId == bulkRequest.Id && (v.Accepted == null || v.Accepted == true))
                    .GroupBy(v => v.OfferId)
                    .ToDictionaryAsync(g => g.Key, g => g.Count(), token);
            }
            if (rawOffers.Length > 0)
            {
                Guid[] businessIds = [.. rawOffers.Select(o => o.BusinessId).Distinct()];
                var visible = await commerce.VisibleSellersAsync(businessIds, token);
                var ratingSummaries = await ratings.SummarizeSellersAsync(businessIds, token);
                var names = visible.ToDictionary(s => (s.Id, s.Role), s => s.Name);
                offers = [.. rawOffers.Select(o =>
                {
                    var sellerRating = ratingSummaries.GetValueOrDefault((o.BusinessId, o.SellerRole));
                    int? voteCount = !showVotes
                        ? null
                        : voteState.VotingFinalisedAtUtc is not null
                            ? o.FinalVoteCount
                            : liveCounts.GetValueOrDefault(o.Id);
                    return new GroupOfferSummary(
                        o.Id,
                        o.BusinessId,
                        names.GetValueOrDefault((o.BusinessId, o.SellerRole)) ?? "Seller",
                        o.SellerRole,
                        o.UnitPrice,
                        o.MinQuantity,
                        o.MaxQuantity,
                        o.DeliveryTimeline,
                        o.ExpiryDate,
                        o.Notes,
                        o.Revision,
                        o.UpdatedAtUtc,
                        bulkRequest.TargetPrice is { } target ? o.UnitPrice <= target : null,
                        sellerRating?.Average,
                        sellerRating?.Count ?? 0,
                        decimal.Round(o.UnitPrice * membership.Quantity, 2),
                        voteCount,
                        o.IsWinningOffer);
                })];
            }
            voting = new GroupVotingSummary(
                votingOpen,
                voteState.IsSingleOfferReview,
                voteState.VotingClosesAtUtc,
                voteState.WinningOfferId,
                myVote?.OfferId,
                myVote?.Accepted,
                BulkPurchaseRequests.TieBreakerRule,
                group.IsOrganiser && group.Status == nameof(BuyingGroupStatus.Negotiating) &&
                    voteState.VotingOpenedAtUtc is null && rawOffers.Length >= 2);
            var myCommitment = await db.BuyingGroupCommitments.AsNoTracking()
                .Where(c => c.RequestId == bulkRequest.Id && c.MemberId == member.Id)
                .SingleOrDefaultAsync(token);
            if (myCommitment is not null)
            {
                var commitState = await db.BulkPurchaseRequests.AsNoTracking()
                    .Where(r => r.Id == bulkRequest.Id)
                    .Select(r => new
                    {
                        r.CommitmentDeadlineUtc,
                        r.CommitmentFinalisedAtUtc,
                        r.MoqShortfallDetected,
                        r.SellerShortfallDecision,
                        r.GroupShortfallDecision,
                        CommittedTotal = r.Commitments.Where(c => c.Status == CommitmentStatus.Confirmed).Sum(c => c.Quantity),
                        ConfirmedCount = r.Commitments.Count(c => c.Status == CommitmentStatus.Confirmed),
                        PendingCount = r.Commitments.Count(c => c.Status == CommitmentStatus.Pending),
                        ExcludedCount = r.Commitments.Count(c => c.Status == CommitmentStatus.Excluded)
                    })
                    .SingleAsync(token);
                var winningOffer = rawOffers.FirstOrDefault(o => o.Id == voteState.WinningOfferId);
                bool windowOpen = commitState.CommitmentFinalisedAtUtc is null &&
                                  commitState.CommitmentDeadlineUtc is { } deadline &&
                                  clock.GetUtcNow() < deadline &&
                                  group.Status == nameof(BuyingGroupStatus.Committed);
                commitment = new GroupCommitmentSummary(
                    myCommitment.Status.ToString(),
                    myCommitment.Quantity,
                    myCommitment.UnitPrice,
                    myCommitment.TotalAmount,
                    winningOffer?.MinQuantity ?? 1,
                    winningOffer?.MaxQuantity ?? myCommitment.Quantity,
                    commitState.CommittedTotal,
                    commitState.ConfirmedCount,
                    commitState.PendingCount,
                    commitState.ExcludedCount,
                    commitState.CommitmentDeadlineUtc,
                    windowOpen,
                    commitState.MoqShortfallDetected,
                    commitState.SellerShortfallDecision.ToString(),
                    commitState.GroupShortfallDecision.ToString(),
                    myCommitment.RecipientName,
                    myCommitment.Phone,
                    myCommitment.AddressLine1,
                    myCommitment.AddressLine2,
                    myCommitment.Town,
                    myCommitment.County,
                    myCommitment.Postcode,
                    myCommitment.PaymentInvoiceReference,
                    myCommitment.ConfirmedAtUtc);
            }
            var manifestRow = await db.GroupOrderManifests.AsNoTracking()
                .Where(m => m.GroupOrder.GroupId == id && m.MemberId == member.Id)
                .Select(m => new
                {
                    OrderId = m.GroupOrderId,
                    m.GroupOrder.Status,
                    m.Quantity,
                    m.GroupOrder.UnitPrice,
                    m.TotalAmount,
                    m.PaymentInvoiceReference,
                    m.EstimatedDeliveryDate,
                    m.TrackingReference,
                    m.DispatchedAtUtc,
                    m.GroupOrder.DeliveredAtUtc,
                    m.GroupOrder.CompletedAtUtc,
                    m.ReceiptConfirmedAtUtc,
                    m.GroupOrder.DisputeWindowEndsOn,
                    m.DisputeReason,
                    m.DisputeNotes,
                    m.DisputedAtUtc,
                    MemberOrderId = m.OrderId,
                    m.InvoiceNumber
                })
                .SingleOrDefaultAsync(token);
            if (manifestRow is not null)
            {
                DateOnly todayIrish = Ireland.Today(clock);
                bool withinWindow = manifestRow.Status == GroupOrderStatus.Delivered &&
                                    manifestRow.DisputeWindowEndsOn is { } end &&
                                    todayIrish <= end;
                groupOrder = new MemberGroupOrderSummary(
                    manifestRow.OrderId,
                    manifestRow.Status.ToString(),
                    manifestRow.Quantity,
                    manifestRow.UnitPrice,
                    manifestRow.TotalAmount,
                    manifestRow.PaymentInvoiceReference,
                    manifestRow.EstimatedDeliveryDate,
                    manifestRow.TrackingReference,
                    manifestRow.DispatchedAtUtc,
                    manifestRow.DeliveredAtUtc,
                    manifestRow.CompletedAtUtc,
                    manifestRow.ReceiptConfirmedAtUtc,
                    manifestRow.DisputeWindowEndsOn,
                    manifestRow.Status == GroupOrderStatus.Delivered && manifestRow.ReceiptConfirmedAtUtc is null && manifestRow.DisputedAtUtc is null,
                    withinWindow && manifestRow.DisputedAtUtc is null,
                    manifestRow.DisputeReason?.ToString(),
                    manifestRow.DisputeNotes,
                    manifestRow.DisputedAtUtc,
                    manifestRow.MemberOrderId,
                    manifestRow.InvoiceNumber);
            }
        }
        bool open = group.Status == nameof(BuyingGroupStatus.Forming) && group.Deadline >= Ireland.Today(clock);
        string? supportEmail = group.IsOrganiser &&
                               group.Status is nameof(BuyingGroupStatus.Negotiating) or nameof(BuyingGroupStatus.Committed) or nameof(BuyingGroupStatus.Completed)
            ? configuration["Suspension:ContactEmail"]
            : null;
        return Results.Ok(new
        {
            Group = group,
            Feed = membership is null ? null : await GroupFeed.ReadAsync(db, profiles, id, membership.OrganiserId, before, token),
            Open = open,
            InvitationActive = open,
            SupportEmail = supportEmail,
            PreferredProducts = membership?.PreferredProducts ?? [],
            PendingAction = membership?.PendingAction?.ToString(),
            membership?.ActionDueOn,
            BulkRequest = bulkRequest,
            Offers = offers,
            Voting = voting,
            Commitment = commitment,
            GroupOrder = groupOrder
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
            Scope = input.Scope!, TargetPrice = input.TargetPrice, Deadline = input.Deadline!.Value, Status = BuyingGroupStatus.Forming,
            Members = { new BuyingGroupMember { MemberId = member.Id, Quantity = input.Quantity ?? 1 } }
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
        LockGroupAsync(db, id, group =>
        {
            bool recruiting = group.Status == BuyingGroupStatus.Forming && group.Deadline >= Ireland.Today(clock);
            return recruiting || (posting && group.Status is BuyingGroupStatus.Negotiating or BuyingGroupStatus.Committed);
        }, apply, token);

    private static Task<IResult> LockGroupAsync(CatalogueDbContext db, Guid id,
        Func<BuyingGroup, bool> canChange, Func<BuyingGroup, Task<IResult?>> apply, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {id}")
                .SingleOrDefaultAsync(token);
            if (group is null)
                return Results.NotFound();
            if (!canChange(group))
                return Results.Conflict();
            if (await apply(group) is { } failure)
                return failure;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });

    private static async Task<IResult> JoinAsync(Guid id, int? quantity, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, BulkPurchaseRequests bulkRequests, AlertSender<CatalogueDbContext> alerts, TimeProvider clock,
        CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        int qty = quantity ?? 1;
        if (qty is < 1 or > BulkPurchaseRequests.MaxQuantity)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["quantity"] = [$"Enter a quantity from 1 to {BulkPurchaseRequests.MaxQuantity:N0}."]
            });

        var meta = await db.BuyingGroups.AsNoTracking()
            .Where(g => g.Id == id)
            .Select(g => new { g.CategoryId, g.ProductId, g.TargetSize, MemberCount = g.Members.Count })
            .SingleOrDefaultAsync(token);
        if (meta is null)
            return Results.NotFound();

        EligibleSeller[]? eligibleSellers = meta.MemberCount + 1 >= meta.TargetSize
            ? await bulkRequests.FindEligibleSellersAsync(meta.CategoryId, meta.ProductId, token)
            : null;

        IResult result = await AttemptJoinAsync();
        // A concurrent join may have brought the group to TargetSize - 1 between our pre-check and the lock.
        if (ReferenceEquals(result, RetryWithSellers))
        {
            eligibleSellers = await bulkRequests.FindEligibleSellersAsync(meta.CategoryId, meta.ProductId, token);
            result = await AttemptJoinAsync();
        }

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;

        Task<IResult> AttemptJoinAsync() => ChangeAsync(db, id, clock, async group =>
        {
            var joined = db.BuyingGroupMembers.Where(m => m.GroupId == id);
            if (await joined.AnyAsync(m => m.MemberId == member.Id, token))
                return Results.NoContent();
            int count = await joined.CountAsync(token);
            if (count >= group.TargetSize)
                return Results.Conflict();
            if (count + 1 == group.TargetSize && eligibleSellers is null)
                return RetryWithSellers;

            db.BuyingGroupMembers.Add(new BuyingGroupMember { GroupId = id, MemberId = member.Id, Quantity = qty });
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = member.Id, Kind = AlertKind.BuyingGroupJoined, SubjectId = id,
                Title = group.Name, CreatedAtUtc = clock.GetUtcNow()
            });
            if (count + 1 == group.TargetSize)
            {
                int combinedQuantity = await joined.SumAsync(m => m.Quantity, token) + qty;
                group.Status = BuyingGroupStatus.Negotiating;
                BulkPurchaseRequests.StageDispatch(db, group, count + 1, combinedQuantity, eligibleSellers!, clock, early: false);
            }
            return null;
        }, token);
    }

    private static async Task<IResult> TriggerEarlyAsync(Guid id, TriggerBulkRequestInput input, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, BulkPurchaseRequests bulkRequests,
        AlertSender<CatalogueDbContext> alerts, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        Dictionary<string, string[]> errors = [];
        if (!input.Confirmed)
            errors["confirmed"] = ["Confirm that you understand starting early reduces negotiating power."];
        if (input.TargetPrice is { } price && !BulkPurchaseRequests.IsValidPrice(price))
            errors["targetPrice"] = ["Enter a positive euro target price with up to two decimal places."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var meta = await db.BuyingGroups.AsNoTracking()
            .Where(g => g.Id == id)
            .Select(g => new { g.OrganiserId, g.CategoryId, g.ProductId })
            .SingleOrDefaultAsync(token);
        if (meta is null)
            return Results.NotFound();
        if (meta.OrganiserId != member.Id)
            return Results.Forbid();

        EligibleSeller[] eligibleSellers = await bulkRequests.FindEligibleSellersAsync(meta.CategoryId, meta.ProductId, token);
        IResult result = await ChangeAsync(db, id, clock, async group =>
        {
            if (group.OrganiserId != member.Id)
                return Results.Forbid();
            var joined = db.BuyingGroupMembers.Where(m => m.GroupId == id);
            int count = await joined.CountAsync(token);
            if (count < 2 || count >= group.TargetSize)
                return Results.Conflict();
            if (input.TargetPrice.HasValue)
                group.TargetPrice = input.TargetPrice;
            int combinedQuantity = await joined.SumAsync(m => m.Quantity, token);
            group.Status = BuyingGroupStatus.Negotiating;
            BulkPurchaseRequests.StageDispatch(db, group, count, combinedQuantity, eligibleSellers, clock, early: true);
            return null;
        }, token);

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    private static async Task<IResult> ReopenRequestAsync(Guid id, ReopenBulkRequestInput input, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, BulkPurchaseRequests bulkRequests,
        AlertSender<CatalogueDbContext> alerts, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        Dictionary<string, string[]> errors = [];
        if (input.ExtendDays is { } days && days is < 1 or > 30)
            errors["extendDays"] = ["Choose a deadline extension from 1 to 30 days."];
        if (input.TargetPrice is { } price && !BulkPurchaseRequests.IsValidPrice(price))
            errors["targetPrice"] = ["Enter a positive euro target price with up to two decimal places."];
        if (input.TargetPrice.HasValue && input.ClearTargetPrice)
            errors["targetPrice"] = ["Choose either a new target price or removing it."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var meta = await db.BuyingGroups.AsNoTracking()
            .Where(g => g.Id == id)
            .Select(g => new { g.OrganiserId, g.CategoryId, g.ProductId })
            .SingleOrDefaultAsync(token);
        if (meta is null)
            return Results.NotFound();
        if (meta.OrganiserId != member.Id)
            return Results.Forbid();

        EligibleSeller[] eligibleSellers = await bulkRequests.FindEligibleSellersAsync(meta.CategoryId, meta.ProductId, token);
        Dictionary<Guid, Guid> existingOwners = await bulkRequests.FindOwnersForExistingTargetsAsync(id, token);

        IResult result = await LockGroupAsync(
            db,
            id,
            group => group.Status == BuyingGroupStatus.Negotiating,
            async group =>
            {
                if (group.OrganiserId != member.Id)
                    return Results.Forbid();
                var request = await db.BulkPurchaseRequests
                    .Include(r => r.Targets)
                    .Include(r => r.Votes)
                    .SingleOrDefaultAsync(r => r.GroupId == id, token);
                if (request is not { NoOffersPrompted: true })
                    return Results.Conflict();
                if (request.Votes.Count > 0)
                    db.BuyingGroupOfferVotes.RemoveRange(request.Votes);
                BulkPurchaseRequests.StageReopen(
                    db,
                    group,
                    request,
                    input.ExtendDays ?? BulkPurchaseRequests.ResponseWindowDays,
                    input.TargetPrice,
                    input.ClearTargetPrice,
                    eligibleSellers,
                    existingOwners,
                    clock);
                return null;
            },
            token);

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    private static async Task<IResult> OpenVotingAsync(Guid id, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, AlertSender<CatalogueDbContext> alerts, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        IResult result = await LockGroupAsync(
            db,
            id,
            group => group.Status == BuyingGroupStatus.Negotiating,
            async group =>
            {
                if (group.OrganiserId != member.Id)
                    return Results.Forbid();
                var request = await db.BulkPurchaseRequests
                    .Include(r => r.Offers)
                    .SingleOrDefaultAsync(r => r.GroupId == id, token);
                if (request is null || request.VotingOpenedAtUtc is not null || request.Offers.Count < 2)
                    return Results.Conflict();
                await BulkPurchaseRequests.OpenVotingAsync(db, group, request, isSingleOffer: false, clock, token);
                return null;
            },
            token);
        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    private static async Task<IResult> VoteAsync(Guid id, VoteOfferInput input, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (input.OfferId == Guid.Empty)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["offerId"] = ["Choose an offer."] });

        return await LockGroupAsync(
            db,
            id,
            group => group.Status == BuyingGroupStatus.Negotiating,
            async group =>
            {
                var membership = await db.BuyingGroupMembers.SingleOrDefaultAsync(
                    m => m.GroupId == id && m.MemberId == member.Id, token);
                if (membership is null)
                    return Results.Forbid();
                var request = await db.BulkPurchaseRequests
                    .Include(r => r.Offers)
                    .SingleOrDefaultAsync(r => r.GroupId == id, token);
                DateTimeOffset now = clock.GetUtcNow();
                if (request is null || request.VotingOpenedAtUtc is null || request.VotingFinalisedAtUtc is not null ||
                    request.VotingClosesAtUtc is not { } closesAt || now >= closesAt)
                    return Results.Conflict();
                if (!request.Offers.Any(o => o.Id == input.OfferId))
                    return Results.NotFound();
                if (request.IsSingleOfferReview && input.Accept is null)
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["accept"] = ["Choose whether to accept or reject this offer."]
                    });

                BuyingGroupOfferVote? existing = await db.BuyingGroupOfferVotes.SingleOrDefaultAsync(
                    v => v.RequestId == request.Id && v.MemberId == member.Id, token);
                if (existing is null)
                {
                    db.BuyingGroupOfferVotes.Add(new BuyingGroupOfferVote
                    {
                        RequestId = request.Id,
                        MemberId = member.Id,
                        OfferId = input.OfferId,
                        Accepted = request.IsSingleOfferReview ? input.Accept : null,
                        CastAtUtc = now
                    });
                }
                else
                {
                    existing.OfferId = input.OfferId;
                    existing.Accepted = request.IsSingleOfferReview ? input.Accept : null;
                    existing.CastAtUtc = now;
                }

                if (membership.PendingAction == BuyingGroupAction.Vote)
                {
                    membership.PendingAction = null;
                    membership.ActionDueOn = null;
                }
                return null;
            },
            token);
    }

    private static async Task<IResult> ConfirmCommitmentAsync(Guid id, ConfirmCommitmentInput input, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, ICommerceDirectory commerce, IOrderingDirectory ordering,
        AlertSender<CatalogueDbContext> alerts, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (input.Validate() is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);

        Guid? createdOrderId = null;
        IResult result = await LockGroupAsync(
            db,
            id,
            group => group.Status == BuyingGroupStatus.Committed,
            async group =>
            {
                var membership = await db.BuyingGroupMembers.SingleOrDefaultAsync(
                    m => m.GroupId == id && m.MemberId == member.Id, token);
                if (membership is null)
                    return Results.Forbid();
                var request = await db.BulkPurchaseRequests
                    .Include(r => r.Offers)
                    .Include(r => r.Commitments)
                    .SingleOrDefaultAsync(r => r.GroupId == id, token);
                DateTimeOffset now = clock.GetUtcNow();
                if (request is null || request.CommitmentFinalisedAtUtc is not null ||
                    request.CommitmentDeadlineUtc is not { } deadline || now >= deadline)
                    return Results.Conflict();

                BuyingGroupCommitment? commitment = request.Commitments.FirstOrDefault(c => c.MemberId == member.Id);
                if (commitment is null || commitment.Status is CommitmentStatus.Excluded or CommitmentStatus.Withdrawn)
                    return Results.Conflict();

                commitment.Status = CommitmentStatus.Confirmed;
                commitment.Quantity = input.Quantity;
                commitment.TotalAmount = decimal.Round(input.Quantity * commitment.UnitPrice, 2);
                commitment.RecipientName = input.RecipientName!.Trim();
                commitment.Phone = input.Phone!.Trim();
                commitment.AddressLine1 = input.Line1!.Trim();
                commitment.AddressLine2 = string.IsNullOrWhiteSpace(input.Line2) ? null : input.Line2.Trim();
                commitment.Town = input.Town!.Trim();
                commitment.County = input.County!.Trim();
                commitment.Postcode = string.IsNullOrWhiteSpace(input.Postcode) ? null : input.Postcode.Trim().ToUpperInvariant();
                commitment.PaymentInvoiceReference ??= $"GP-{request.Id:N}"[..11].ToUpperInvariant() + "-" + $"{member.Id:N}"[..6].ToUpperInvariant();
                commitment.ConfirmedAtUtc = now;

                membership.Quantity = input.Quantity;
                membership.PendingAction = null;
                membership.ActionDueOn = null;

                bool allConfirmed = request.Commitments.All(c => c.Status == CommitmentStatus.Confirmed);
                SellerGroupOffer? winner = request.Offers.FirstOrDefault(o => o.Id == request.WinningOfferId);
                int committedQty = request.Commitments.Where(c => c.Status == CommitmentStatus.Confirmed).Sum(c => c.Quantity);
                if (allConfirmed && winner is not null && committedQty >= winner.MinQuantity)
                {
                    GroupOrder? createdOrder = await GroupOrderFulfilment.StageCreateOrderAsync(
                        db, group, request, winner, commerce, clock, token);
                    createdOrderId = createdOrder?.Id;
                }
                return null;
            },
            token);
        if (createdOrderId is { } orderId)
        {
            await GroupOrderFulfilment.EnsureInvoicesCreatedAsync(db, ordering, orderId, token);
            await alerts.DeliverAsync(token);
        }
        return result;
    }

    private static async Task<IResult> GroupShortfallDecisionAsync(Guid id, ShortfallDecisionInput input, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, ICommerceDirectory commerce, IOrderingDirectory ordering,
        AlertSender<CatalogueDbContext> alerts, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (!Enum.TryParse<ShortfallDecision>(input.Decision, ignoreCase: true, out ShortfallDecision decision) ||
            decision == ShortfallDecision.None)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["decision"] = ["Choose HonourLowerVolume, Renegotiate, or Withdraw."]
            });
        }

        Guid? createdOrderId = null;
        IResult result = await LockGroupAsync(
            db,
            id,
            group => group.Status == BuyingGroupStatus.Committed,
            async group =>
            {
                if (group.OrganiserId != member.Id)
                    return Results.Forbid();
                var request = await db.BulkPurchaseRequests
                    .Include(r => r.Offers)
                    .Include(r => r.Commitments)
                    .SingleOrDefaultAsync(r => r.GroupId == id, token);
                SellerGroupOffer? winner = request?.Offers.FirstOrDefault(o => o.Id == request.WinningOfferId);
                if (request is null || winner is null || !request.MoqShortfallDetected)
                    return Results.Conflict();
                GroupOrder? created = await BulkPurchaseRequests.ApplyShortfallDecisionAsync(
                    db, group, request, winner, decision, isSeller: false, clock, commerce, token);
                createdOrderId = created?.Id;
                return null;
            },
            token);
        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
        {
            if (createdOrderId is { } orderId)
                await GroupOrderFulfilment.EnsureInvoicesCreatedAsync(db, ordering, orderId, token);
            await alerts.DeliverAsync(token);
        }
        return result;
    }

    private static async Task<IResult> DissolveAsync(Guid id, ClaimsPrincipal user, IMemberDirectory members,
        CatalogueDbContext db, AlertSender<CatalogueDbContext> alerts, IConfiguration configuration, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        DateOnly today = Ireland.Today(clock);
        IResult result = await LockGroupAsync(
            db,
            id,
            group => group.Status is BuyingGroupStatus.Forming or BuyingGroupStatus.Negotiating
                or BuyingGroupStatus.Committed or BuyingGroupStatus.Completed,
            async group =>
            {
                if (group.OrganiserId != member.Id)
                    return Results.Forbid();

                string feedMessage;
                if (group.Status == BuyingGroupStatus.Forming && group.Deadline >= today)
                {
                    feedMessage = "The group was dissolved by the organiser.";
                }
                else if (group.Status == BuyingGroupStatus.Negotiating)
                {
                    var request = await db.BulkPurchaseRequests.SingleOrDefaultAsync(r => r.GroupId == id, token);
                    if (request is not { NoOffersPrompted: true })
                        return Results.Conflict(new
                        {
                            detail = "Self-service dissolution is unavailable once negotiations start. Contact platform support.",
                            supportEmail = configuration["Suspension:ContactEmail"]
                        });
                    request.NoOffersPrompted = false;
                    feedMessage = "The group was dissolved after receiving no seller offers.";
                }
                else if (group.Status is BuyingGroupStatus.Committed or BuyingGroupStatus.Completed)
                {
                    return Results.Conflict(new
                    {
                        detail = "Self-service dissolution is unavailable once negotiations start. Contact platform support.",
                        supportEmail = configuration["Suspension:ContactEmail"]
                    });
                }
                else
                    return Results.Conflict();

                DateTimeOffset now = clock.GetUtcNow();
                group.Status = BuyingGroupStatus.Dissolved;
                group.ClosedAtUtc = now;
                GroupFeed.Record(db, id, feedMessage, clock);
                Guid[] memberIds = await db.BuyingGroupMembers.AsNoTracking()
                    .Where(m => m.GroupId == id)
                    .Select(m => m.MemberId)
                    .ToArrayAsync(token);
                foreach (Guid memberId in memberIds)
                {
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = memberId,
                        Kind = AlertKind.BuyingGroupDissolved,
                        SubjectId = id,
                        Title = group.Name,
                        CreatedAtUtc = now
                    });
                }
                return null;
            },
            token);

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    private static async Task<IResult> DismissSuggestionAsync(Guid id, ClaimsPrincipal user,
        IMemberDirectory members, CatalogueDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();
        if (!await db.BuyingGroups.AsNoTracking().AnyAsync(g => g.Id == id, token))
            return Results.NotFound();

        db.DismissedGroupSuggestions.Add(new DismissedGroupSuggestion
        {
            MemberId = member.Id,
            GroupId = id,
            DismissedAtUtc = clock.GetUtcNow()
        });
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateKey(error) || SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            db.ChangeTracker.Clear();
        }
        return Results.NoContent();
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
