using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed class BuyingGroupLifecycle(
    CatalogueDbContext db,
    TimeProvider clock,
    ILogger<BuyingGroupLifecycle> logger)
{
    private const int BatchSize = 200;
    internal const int ArchiveAfterDays = 30;

    internal async Task CheckAsync(CancellationToken token)
    {
        try
        {
            await ExpireOverdueAsync(token);
            await ArchiveClosedAsync(token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(error, "Buying group lifecycle checks will run again next minute");
        }
    }

    private async Task ExpireOverdueAsync(CancellationToken token)
    {
        DateOnly today = Ireland.Today(clock);
        Guid[] groupIds = await db.BuyingGroups.AsNoTracking()
            .Where(g => g.Status == BuyingGroupStatus.Forming && g.Deadline < today)
            .OrderBy(g => g.Deadline)
            .ThenBy(g => g.Id)
            .Select(g => g.Id)
            .Take(BatchSize)
            .ToArrayAsync(token);

        foreach (Guid groupId in groupIds)
        {
            token.ThrowIfCancellationRequested();
            await ExpireSingleAsync(groupId, today, token);
        }
    }

    private Task ExpireSingleAsync(Guid groupId, DateOnly today, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {groupId}")
                .SingleOrDefaultAsync(token);
            if (group is not { Status: BuyingGroupStatus.Forming } || group.Deadline >= today)
                return;

            DateTimeOffset now = clock.GetUtcNow();
            group.Status = BuyingGroupStatus.Expired;
            group.ClosedAtUtc = now;
            GroupFeed.Record(
                db,
                group.Id,
                "The recruitment deadline passed before the target was reached. This group has expired.",
                clock);

            Guid[] memberIds = await db.BuyingGroupMembers.AsNoTracking()
                .Where(m => m.GroupId == group.Id)
                .Select(m => m.MemberId)
                .ToArrayAsync(token);
            foreach (Guid memberId in memberIds)
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = memberId,
                    Kind = AlertKind.BuyingGroupExpired,
                    SubjectId = group.Id,
                    Title = group.Name,
                    CreatedAtUtc = now
                });
            }

            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });

    private async Task ArchiveClosedAsync(CancellationToken token)
    {
        DateTimeOffset cutoff = clock.GetUtcNow().AddDays(-ArchiveAfterDays);
        Guid[] groupIds = await db.BuyingGroups.AsNoTracking()
            .Where(g => (g.Status == BuyingGroupStatus.Expired || g.Status == BuyingGroupStatus.Dissolved) &&
                        g.ClosedAtUtc != null &&
                        g.ClosedAtUtc <= cutoff &&
                        g.ArchivedAtUtc == null)
            .OrderBy(g => g.ClosedAtUtc)
            .ThenBy(g => g.Id)
            .Select(g => g.Id)
            .Take(BatchSize)
            .ToArrayAsync(token);

        foreach (Guid groupId in groupIds)
        {
            token.ThrowIfCancellationRequested();
            await ArchiveSingleAsync(groupId, cutoff, token);
        }
    }

    private Task ArchiveSingleAsync(Guid groupId, DateTimeOffset cutoff, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var group = await db.BuyingGroups
                .FromSql($"SELECT * FROM [catalogue].[BuyingGroups] WITH (UPDLOCK) WHERE Id = {groupId}")
                .SingleOrDefaultAsync(token);
            if (group is null ||
                group.ArchivedAtUtc is not null ||
                group.Status is not (BuyingGroupStatus.Expired or BuyingGroupStatus.Dissolved) ||
                group.ClosedAtUtc is not { } closedAt ||
                closedAt > cutoff)
                return;

            group.ArchivedAtUtc = clock.GetUtcNow();
            GroupFeed.Record(db, group.Id, "This group has been archived after 30 days.", clock);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        });
}
