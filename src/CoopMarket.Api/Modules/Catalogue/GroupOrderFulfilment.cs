using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record UpdateGroupOrderStatusInput(
    string? Status,
    Guid? ManifestId = null,
    DateOnly? EstimatedDeliveryDate = null,
    string? TrackingReference = null);

internal sealed record RaiseGroupOrderDisputeInput(string? Reason, string? Notes);

internal sealed record GroupOrderManifestSummary(
    Guid Id,
    Guid MemberId,
    int Quantity,
    decimal TotalAmount,
    string RecipientName,
    string Phone,
    string AddressLine1,
    string? AddressLine2,
    string Town,
    string County,
    string? Postcode,
    string? PaymentInvoiceReference,
    DateOnly? EstimatedDeliveryDate,
    string? TrackingReference,
    DateTimeOffset? DispatchedAtUtc,
    DateTimeOffset? ReceiptConfirmedAtUtc,
    string? DisputeReason,
    string? DisputeNotes,
    DateTimeOffset? DisputedAtUtc,
    Guid? OrderId = null,
    int? InvoiceNumber = null);

internal sealed record SellerGroupOrderSummary(
    Guid Id,
    Guid GroupId,
    string GroupName,
    string Status,
    int TotalQuantity,
    decimal UnitPrice,
    decimal TotalAmount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ProcessingAtUtc,
    DateTimeOffset? DispatchedAtUtc,
    DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? CompletedAtUtc,
    DateOnly? DisputeWindowEndsOn,
    GroupOrderManifestSummary[] Manifests);

internal sealed record MemberGroupOrderSummary(
    Guid Id,
    string Status,
    int Quantity,
    decimal UnitPrice,
    decimal TotalAmount,
    string? PaymentInvoiceReference,
    DateOnly? EstimatedDeliveryDate,
    string? TrackingReference,
    DateTimeOffset? DispatchedAtUtc,
    DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? CompletedAtUtc,
    DateTimeOffset? ReceiptConfirmedAtUtc,
    DateOnly? DisputeWindowEndsOn,
    bool CanConfirmReceipt,
    bool CanRaiseDispute,
    string? DisputeReason,
    string? DisputeNotes,
    DateTimeOffset? DisputedAtUtc,
    Guid? OrderId = null,
    int? InvoiceNumber = null);

internal sealed class GroupOrderFulfilment(
    CatalogueDbContext db,
    ICommerceDirectory commerce,
    IOrderingDirectory ordering,
    TimeProvider clock,
    ILogger<GroupOrderFulfilment> logger)
{
    private const int BatchSize = 200;

    internal static async Task<GroupOrder?> StageCreateOrderAsync(
        CatalogueDbContext db,
        BuyingGroup group,
        BulkPurchaseRequest request,
        SellerGroupOffer winner,
        ICommerceDirectory commerce,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await db.GroupOrders.AnyAsync(o => o.RequestId == request.Id, token))
            return null;

        BuyingGroupCommitment[] confirmed =
        [
            .. request.Commitments.Where(c => c.Status == CommitmentStatus.Confirmed)
        ];
        if (confirmed.Length == 0)
            return null;

        DateTimeOffset now = clock.GetUtcNow();
        int totalQty = confirmed.Sum(c => c.Quantity);
        decimal totalAmount = confirmed.Sum(c => c.TotalAmount);
        var order = new GroupOrder
        {
            Id = Guid.NewGuid(),
            GroupId = group.Id,
            RequestId = request.Id,
            BusinessId = winner.BusinessId,
            SellerRole = winner.SellerRole,
            Status = GroupOrderStatus.Placed,
            TotalQuantity = totalQty,
            UnitPrice = winner.UnitPrice,
            TotalAmount = totalAmount,
            CreatedAtUtc = now
        };
        foreach (BuyingGroupCommitment c in confirmed)
        {
            order.Manifests.Add(new GroupOrderManifest
            {
                Id = Guid.NewGuid(),
                GroupOrderId = order.Id,
                MemberId = c.MemberId,
                Quantity = c.Quantity,
                TotalAmount = c.TotalAmount,
                RecipientName = c.RecipientName ?? "Member",
                Phone = c.Phone ?? "",
                AddressLine1 = c.AddressLine1 ?? "",
                AddressLine2 = c.AddressLine2,
                Town = c.Town ?? "",
                County = c.County ?? "",
                Postcode = c.Postcode,
                PaymentInvoiceReference = c.PaymentInvoiceReference
            });
        }

        db.GroupOrders.Add(order);
        group.Status = BuyingGroupStatus.Fulfilled;
        request.CommitmentFinalisedAtUtc ??= now;

        GroupFeed.Record(
            db,
            group.Id,
            $"Consolidated group order created for {totalQty} {(totalQty == 1 ? "unit" : "units")} across {confirmed.Length} {(confirmed.Length == 1 ? "member" : "members")}. The group is now Fulfilled.",
            clock);

        Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync([winner.BusinessId], token);
        if (owners.TryGetValue(winner.BusinessId, out Guid sellerOwner))
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = sellerOwner,
                Kind = AlertKind.GroupOrderCreated,
                SubjectId = order.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }
        return order;
    }

    internal static async Task<IResult> ListForSellerAsync(
        HttpContext context,
        SellerCatalogues catalogues,
        CatalogueDbContext db,
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { } business } catalogue)
            return Results.Forbid();

        CommerceRole sellerRole = catalogue.SellerRole;
        var orders = await db.GroupOrders.AsNoTracking()
            .Where(o => o.BusinessId == business.Id && o.SellerRole == sellerRole)
            .OrderByDescending(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .Select(o => new SellerGroupOrderSummary(
                o.Id,
                o.GroupId,
                o.Group.Name,
                o.Status.ToString(),
                o.TotalQuantity,
                o.UnitPrice,
                o.TotalAmount,
                o.CreatedAtUtc,
                o.ProcessingAtUtc,
                o.DispatchedAtUtc,
                o.DeliveredAtUtc,
                o.CompletedAtUtc,
                o.DisputeWindowEndsOn,
                o.Manifests.OrderBy(m => m.RecipientName).ThenBy(m => m.Id)
                    .Select(m => new GroupOrderManifestSummary(
                        m.Id, m.MemberId, m.Quantity, m.TotalAmount, m.RecipientName, m.Phone,
                        m.AddressLine1, m.AddressLine2, m.Town, m.County, m.Postcode,
                        m.PaymentInvoiceReference, m.EstimatedDeliveryDate, m.TrackingReference,
                        m.DispatchedAtUtc, m.ReceiptConfirmedAtUtc,
                        m.DisputeReason.HasValue ? m.DisputeReason.Value.ToString() : null,
                        m.DisputeNotes, m.DisputedAtUtc, m.OrderId, m.InvoiceNumber))
                    .ToArray()))
            .ToArrayAsync(token);
        return Results.Ok(new { Items = orders });
    }

    internal static async Task<IResult> UpdateStatusAsync(
        Guid orderId,
        UpdateGroupOrderStatusInput input,
        HttpContext context,
        SellerCatalogues catalogues,
        CatalogueDbContext db,
        AlertSender<CatalogueDbContext> alerts,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await catalogues.FindAsync(context, null, token) is not { Business: { } business } catalogue)
            return Results.Forbid();
        if (!Enum.TryParse<GroupOrderStatus>(input.Status, ignoreCase: true, out GroupOrderStatus next) ||
            next is not (GroupOrderStatus.Processing or GroupOrderStatus.Dispatched or GroupOrderStatus.Delivered))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = ["Choose Processing, Dispatched, or Delivered."]
            });
        }

        string? tracking = string.IsNullOrWhiteSpace(input.TrackingReference) ? null : input.TrackingReference.Trim();
        if (next == GroupOrderStatus.Dispatched)
        {
            Dictionary<string, string[]> errors = [];
            if (input.EstimatedDeliveryDate is null)
                errors["estimatedDeliveryDate"] = ["Enter an estimated delivery date."];
            if (tracking is null || tracking.Length > GroupOrder.TrackingLimit)
                errors["trackingReference"] = [$"Enter a tracking reference of up to {GroupOrder.TrackingLimit} characters."];
            if (errors.Count > 0)
                return Results.ValidationProblem(errors);
        }

        Guid? groupId = await db.GroupOrders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => (Guid?)o.GroupId)
            .SingleOrDefaultAsync(token);
        if (groupId is not { } gid)
            return Results.NotFound();

        CommerceRole sellerRole = catalogue.SellerRole;
        IResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {gid}")
                .SingleOrDefaultAsync(token);
            var order = await db.GroupOrders
                .Include(o => o.Manifests)
                .SingleOrDefaultAsync(o => o.Id == orderId, token);
            if (group is null || order is null)
                return Results.NotFound();
            if (order.BusinessId != business.Id || order.SellerRole != sellerRole)
                return Results.Forbid();

            bool validTransition = (order.Status, next) switch
            {
                (GroupOrderStatus.Placed, GroupOrderStatus.Processing) => true,
                (GroupOrderStatus.Processing, GroupOrderStatus.Dispatched) => true,
                (GroupOrderStatus.Dispatched, GroupOrderStatus.Dispatched) when input.ManifestId.HasValue => true,
                (GroupOrderStatus.Dispatched, GroupOrderStatus.Delivered) => true,
                _ => false
            };
            if (!validTransition)
                return Results.Conflict();

            DateTimeOffset now = clock.GetUtcNow();
            DateOnly today = Ireland.Day(now);

            if (next == GroupOrderStatus.Processing)
            {
                order.Status = GroupOrderStatus.Processing;
                order.ProcessingAtUtc = now;
                GroupFeed.Record(db, gid, "The winning seller started processing the group order.", clock);
            }
            else if (next == GroupOrderStatus.Dispatched)
            {
                GroupOrderManifest[] targets = input.ManifestId is { } manifestId
                    ? [.. order.Manifests.Where(m => m.Id == manifestId)]
                    : [.. order.Manifests];
                if (targets.Length == 0)
                    return Results.NotFound();

                order.Status = GroupOrderStatus.Dispatched;
                order.DispatchedAtUtc ??= now;
                foreach (GroupOrderManifest manifest in targets)
                {
                    manifest.EstimatedDeliveryDate = input.EstimatedDeliveryDate;
                    manifest.TrackingReference = tracking;
                    manifest.DispatchedAtUtc = now;
                    string title = Fit($"{group.Name} · Est. {input.EstimatedDeliveryDate:d MMM yyyy} · Tracking {tracking}");
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = manifest.MemberId,
                        Kind = AlertKind.GroupOrderDispatched,
                        SubjectId = gid,
                        Title = title,
                        CreatedAtUtc = now
                    });
                }
                GroupFeed.Record(
                    db,
                    gid,
                    $"Group order dispatched (est. delivery {input.EstimatedDeliveryDate:d MMM yyyy}, tracking {tracking}).",
                    clock);
            }
            else if (next == GroupOrderStatus.Delivered)
            {
                order.Status = GroupOrderStatus.Delivered;
                order.DeliveredAtUtc = now;
                order.DisputeWindowEndsOn = today.AddDays(GroupOrder.DisputeWindowDays);
                foreach (GroupOrderManifest manifest in order.Manifests)
                {
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = manifest.MemberId,
                        Kind = AlertKind.GroupOrderDelivered,
                        SubjectId = gid,
                        Title = group.Name,
                        CreatedAtUtc = now
                    });
                }
                GroupFeed.Record(
                    db,
                    gid,
                    $"Group order marked Delivered. Members have 14 days (until {order.DisputeWindowEndsOn:d MMM yyyy}) to confirm receipt or report an issue.",
                    clock);
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    internal static async Task<IResult> ConfirmReceiptAsync(
        Guid id,
        System.Security.Claims.ClaimsPrincipal user,
        IMemberDirectory members,
        CatalogueDbContext db,
        ICommerceDirectory commerce,
        AlertSender<CatalogueDbContext> alerts,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        IResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {id}")
                .SingleOrDefaultAsync(token);
            var order = await db.GroupOrders
                .Include(o => o.Manifests)
                .SingleOrDefaultAsync(o => o.GroupId == id, token);
            if (group is null || order is null)
                return Results.NotFound();

            GroupOrderManifest? manifest = order.Manifests.FirstOrDefault(m => m.MemberId == member.Id);
            if (manifest is null)
                return Results.Forbid();
            if (order.Status is not (GroupOrderStatus.Delivered or GroupOrderStatus.Complete))
                return Results.Conflict();
            if (manifest.DisputedAtUtc is not null)
                return Results.Conflict();

            if (manifest.ReceiptConfirmedAtUtc is null)
            {
                DateTimeOffset now = clock.GetUtcNow();
                manifest.ReceiptConfirmedAtUtc = now;
                if (order.Status == GroupOrderStatus.Delivered &&
                    order.Manifests.All(m => m.ReceiptConfirmedAtUtc is not null && m.DisputedAtUtc is null))
                {
                    await CompleteOrderAsync(db, group, order, commerce, clock, token);
                }
                await db.SaveChangesAsync(token);
            }
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    internal static async Task<IResult> RaiseDisputeAsync(
        Guid id,
        RaiseGroupOrderDisputeInput input,
        System.Security.Claims.ClaimsPrincipal user,
        IMemberDirectory members,
        CatalogueDbContext db,
        ICommerceDirectory commerce,
        AlertSender<CatalogueDbContext> alerts,
        TimeProvider clock,
        CancellationToken token)
    {
        if (await members.FindAsync(user, token) is not { } member)
            return Results.Forbid();

        Dictionary<string, string[]> errors = [];
        if (!Enum.TryParse<GroupPortionDisputeReason>(input.Reason, ignoreCase: true, out var reason))
            errors["reason"] = ["Choose Damaged, Incomplete, or Missing."];
        string? notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes is null || notes.Length > GroupOrderManifest.DisputeNotesLimit)
            errors["notes"] = [$"Describe the issue in up to {GroupOrderManifest.DisputeNotesLimit:N0} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        IResult result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {id}")
                .SingleOrDefaultAsync(token);
            var order = await db.GroupOrders
                .Include(o => o.Manifests)
                .SingleOrDefaultAsync(o => o.GroupId == id, token);
            if (group is null || order is null)
                return Results.NotFound();

            GroupOrderManifest? manifest = order.Manifests.FirstOrDefault(m => m.MemberId == member.Id);
            if (manifest is null)
                return Results.Forbid();

            DateOnly today = Ireland.Today(clock);
            if (order.Status != GroupOrderStatus.Delivered ||
                order.DisputeWindowEndsOn is not { } windowEnd ||
                today > windowEnd)
                return Results.Conflict();

            DateTimeOffset now = clock.GetUtcNow();
            manifest.DisputeReason = reason;
            manifest.DisputeNotes = notes;
            manifest.DisputedAtUtc = now;

            Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync([order.BusinessId], token);
            if (owners.TryGetValue(order.BusinessId, out Guid sellerOwner))
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = sellerOwner,
                    Kind = AlertKind.GroupOrderDisputeRaised,
                    SubjectId = order.Id,
                    Title = Fit($"{group.Name} · {reason}"),
                    CreatedAtUtc = now
                });
            }
            GroupFeed.Record(db, id, "A member reported an issue with their delivery portion.", clock);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        });

        if (result is Microsoft.AspNetCore.Http.HttpResults.NoContent)
            await alerts.DeliverAsync(token);
        return result;
    }

    internal static async Task EnsureInvoicesCreatedAsync(
        CatalogueDbContext db,
        IOrderingDirectory ordering,
        Guid groupOrderId,
        CancellationToken token)
    {
        var order = await db.GroupOrders
            .Include(o => o.Manifests)
            .Include(o => o.Group)
            .SingleOrDefaultAsync(o => o.Id == groupOrderId, token);
        if (order is null || order.Manifests.Count == 0 || order.Manifests.All(m => m.OrderId.HasValue))
            return;

        string productName = order.Group.Focus;
        string productSku = $"GP-{order.Group.Id:N}"[..11].ToUpperInvariant();
        string productUnit = "unit";
        decimal? vatRate = 23m;

        if (order.Group.ProductId is { } productId)
        {
            var product = await db.Products.AsNoTracking()
                .Where(p => p.Id == productId)
                .Select(p => new { p.Name, p.Sku, p.Unit, p.VatRate })
                .SingleOrDefaultAsync(token);
            if (product is not null)
            {
                productName = product.Name;
                productSku = product.Sku;
                productUnit = product.Unit;
                vatRate = product.VatRate;
            }
        }

        var input = new CreateGroupInvoicesInput(
            order.Id,
            order.GroupId,
            order.Group.Name,
            order.BusinessId,
            order.SellerRole,
            order.Group.ProductId,
            productName,
            productSku,
            productUnit,
            vatRate,
            order.UnitPrice,
            [.. order.Manifests.Select(m => new GroupInvoiceMemberInput(
                m.MemberId,
                m.Quantity,
                m.RecipientName,
                m.Phone,
                m.AddressLine1,
                m.AddressLine2,
                m.Town,
                m.County,
                m.Postcode,
                m.PaymentInvoiceReference))]);

        CreatedGroupInvoice[] created = await ordering.CreateGroupPurchaseInvoicesAsync(input, token);
        if (created.Length == 0)
            return;

        Dictionary<Guid, CreatedGroupInvoice> byMember = created.ToDictionary(c => c.MemberId);
        bool changed = false;
        foreach (GroupOrderManifest manifest in order.Manifests)
        {
            if (byMember.TryGetValue(manifest.MemberId, out CreatedGroupInvoice? inv))
            {
                if (manifest.OrderId != inv.OrderId || manifest.InvoiceNumber != inv.InvoiceNumber)
                {
                    manifest.OrderId = inv.OrderId;
                    manifest.InvoiceNumber = inv.InvoiceNumber;
                    manifest.PaymentInvoiceReference = $"INV-{inv.InvoiceNumber:D6}";
                    changed = true;
                }
            }
        }
        if (changed)
            await db.SaveChangesAsync(token);
    }

    internal async Task EnsurePendingInvoicesAsync(CancellationToken token)
    {
        try
        {
            Guid[] orderIds = await db.GroupOrders.AsNoTracking()
                .Where(o => o.Manifests.Any(m => m.OrderId == null))
                .OrderBy(o => o.CreatedAtUtc)
                .ThenBy(o => o.Id)
                .Select(o => o.Id)
                .Take(BatchSize)
                .ToArrayAsync(token);
            foreach (Guid orderId in orderIds)
            {
                token.ThrowIfCancellationRequested();
                await EnsureInvoicesCreatedAsync(db, ordering, orderId, token);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(error, "Pending group purchase invoices will be retried next minute");
        }
    }

    internal async Task CheckAutoCompleteAsync(CancellationToken token)
    {
        DateOnly today = Ireland.Today(clock);
        try
        {
            Guid[] groupIds = await db.GroupOrders.AsNoTracking()
                .Where(o => o.Status == GroupOrderStatus.Delivered &&
                            o.DisputeWindowEndsOn != null &&
                            o.DisputeWindowEndsOn < today &&
                            !o.Manifests.Any(m => m.DisputedAtUtc != null))
                .OrderBy(o => o.DisputeWindowEndsOn)
                .ThenBy(o => o.Id)
                .Select(o => o.GroupId)
                .Take(BatchSize)
                .ToArrayAsync(token);

            foreach (Guid groupId in groupIds)
            {
                token.ThrowIfCancellationRequested();
                await AutoCompleteSingleAsync(groupId, today, token);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(error, "Group order auto-completion will run again next minute");
        }
    }

    private Task AutoCompleteSingleAsync(Guid groupId, DateOnly today, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {groupId}")
                .SingleOrDefaultAsync(token);
            var order = await db.GroupOrders
                .Include(o => o.Manifests)
                .SingleOrDefaultAsync(o => o.GroupId == groupId, token);
            if (group is null || order is not { Status: GroupOrderStatus.Delivered, DisputeWindowEndsOn: { } end } ||
                end >= today || order.Manifests.Any(m => m.DisputedAtUtc is not null))
                return;

            await CompleteOrderAsync(db, group, order, commerce, clock, token);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });

    private static async Task CompleteOrderAsync(
        CatalogueDbContext db,
        BuyingGroup group,
        GroupOrder order,
        ICommerceDirectory commerce,
        TimeProvider clock,
        CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        order.Status = GroupOrderStatus.Complete;
        order.CompletedAtUtc = now;
        foreach (GroupOrderManifest manifest in order.Manifests)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = manifest.MemberId,
                Kind = AlertKind.GroupOrderCompleted,
                SubjectId = group.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }
        Dictionary<Guid, Guid> owners = await commerce.FindOwnersAsync([order.BusinessId], token);
        if (owners.TryGetValue(order.BusinessId, out Guid sellerOwner))
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = sellerOwner,
                Kind = AlertKind.GroupOrderCompletedSeller,
                SubjectId = order.Id,
                Title = group.Name,
                CreatedAtUtc = now
            });
        }
        GroupFeed.Record(
            db,
            group.Id,
            "Group order is Complete. Participating members and the seller are invited to leave ratings.",
            clock);
    }

    private static string Fit(string text) =>
        text.Length <= Alert.TitleMaxLength ? text : text[..(Alert.TitleMaxLength - 1)] + "…";
}
