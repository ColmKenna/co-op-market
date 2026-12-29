using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Net;
using System.Xml.Linq;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class BatchDeliveryAndMutationTests(SqlServerFixture sqlServer, Xunit.Abstractions.ITestOutputHelper output) : LadderTests(sqlServer)
{
    [Fact]
    public async Task Should_Deliver200AlertsInAtMost6SqlRoundTrips_AndDeleteOutboxInOneQuery()
    {
        Guid aliceId = await MemberIdAsync("alice");
        await WithAsync<ExchangesDbContext, int>(db =>
        {
            for (int i = 0; i < 200; i++)
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = aliceId,
                    Kind = AlertKind.ListingChanged,
                    SubjectId = Guid.NewGuid(),
                    Title = $"Listing {i}",
                    CreatedAtUtc = Clock.GetUtcNow()
                });
            }

            return db.SaveChangesAsync();
        });

        using var counter = new SqlCommandCounter();
        await WithAsync<AlertSender<ExchangesDbContext>, bool>(async sender =>
        {
            await sender.DeliverAsync(CancellationToken.None);
            return true;
        });

        // Constant round-trips: SELECT outbox, SELECT names, SELECT existing alerts, 2 batched INSERTs (Alerts + EmailQueue), DELETE outbox.
        Assert.InRange(counter.Commands.Count, 1, 6);
        Assert.Single(counter.Commands, sql =>
            sql.Contains("DELETE", StringComparison.OrdinalIgnoreCase) &&
            sql.Contains("OutgoingAlerts", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, await WithAsync<ExchangesDbContext, int>(db => db.OutgoingAlerts.CountAsync()));
        Assert.Equal(200, await WithAsync<AlertsDbContext, int>(db => db.Alerts.CountAsync(a => a.MemberId == aliceId)));
        Assert.Equal(200, await WithAsync<AlertsDbContext, int>(db => db.EmailQueue.CountAsync(e => e.MemberId == aliceId)));
    }

    [Fact]
    public async Task Should_PreserveBatchAlertSemantics_ForUrgentSettlement_MessageDeduplication_DuplicateIds_AndDepartedMembers()
    {
        Guid aliceId = await MemberIdAsync("alice");
        Guid bobId = await MemberIdAsync("bob");
        Guid departedMemberId = Guid.NewGuid();

        Guid settledDbSubject = Guid.NewGuid();
        Guid unsettledDbSubject = Guid.NewGuid();
        Guid settledInBatchSubject = Guid.NewGuid();
        Guid messageKeepsUrgentSubject = Guid.NewGuid();
        Guid outOfOrderSubject = Guid.NewGuid();
        Guid unseenMsgSubject = Guid.NewGuid();
        Guid seenMsgSubject = Guid.NewGuid();
        Guid newMsgSubject = Guid.NewGuid();

        DateTimeOffset t0 = Clock.GetUtcNow();
        DateTimeOffset t1 = t0.AddMinutes(1);
        DateTimeOffset t2 = t0.AddMinutes(2);

        Guid existingAlertId = Guid.NewGuid();
        Guid dbUrgentToSettleId = Guid.NewGuid();
        Guid dbUrgentToKeepId = Guid.NewGuid();

        await WithAsync<AlertsDbContext, int>(db =>
        {
            db.Alerts.AddRange(
                new Alert
                {
                    Id = dbUrgentToSettleId,
                    MemberId = aliceId,
                    Kind = AlertKind.RequestExpiring,
                    SubjectId = settledDbSubject,
                    Title = "Settled from DB",
                    CreatedAtUtc = t0,
                    IsUrgent = true
                },
                new Alert
                {
                    Id = dbUrgentToKeepId,
                    MemberId = aliceId,
                    Kind = AlertKind.LoanDueSoon,
                    SubjectId = unsettledDbSubject,
                    Title = "Unsettled from DB",
                    CreatedAtUtc = t0,
                    IsUrgent = true
                },
                new Alert
                {
                    Id = Guid.NewGuid(),
                    MemberId = aliceId,
                    Kind = AlertKind.MessageReceived,
                    SubjectId = unseenMsgSubject,
                    Title = "Existing unseen message",
                    CreatedAtUtc = t0,
                    IsSeen = false
                },
                new Alert
                {
                    Id = Guid.NewGuid(),
                    MemberId = aliceId,
                    Kind = AlertKind.MessageReceived,
                    SubjectId = seenMsgSubject,
                    Title = "Existing seen message",
                    CreatedAtUtc = t0,
                    IsSeen = true
                },
                new Alert
                {
                    Id = existingAlertId,
                    MemberId = bobId,
                    Kind = AlertKind.ListingChanged,
                    SubjectId = Guid.NewGuid(),
                    Title = "Already delivered",
                    CreatedAtUtc = t0
                });
            return db.SaveChangesAsync();
        });

        Guid inBatchUrgentSettledId = Guid.NewGuid();
        Guid inBatchUrgentKeptId = Guid.NewGuid();
        Guid inBatchOutOfOrderUrgentId = Guid.NewGuid();
        Guid duplicateInBatchId = Guid.NewGuid();

        List<OutgoingAlert> batch =
        [
            // Settles dbUrgentToSettleId
            new() { MemberId = aliceId, Kind = AlertKind.RequestExpired, SubjectId = settledDbSubject, Title = "Expired", CreatedAtUtc = t2 },
            // Must NOT settle dbUrgentToKeepId
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = unsettledDbSubject, Title = "Msg", CreatedAtUtc = t2 },
            new() { MemberId = aliceId, Kind = AlertKind.MemberSuspended, SubjectId = unsettledDbSubject, Title = "Susp", CreatedAtUtc = t2 },
            // In-batch urgent alert followed by newer settling alert -> urgent alert becomes non-urgent
            new() { AlertId = inBatchUrgentSettledId, MemberId = aliceId, Kind = AlertKind.RequestExpiring, SubjectId = settledInBatchSubject, Title = "Expiring", CreatedAtUtc = t1 },
            new() { MemberId = aliceId, Kind = AlertKind.RequestExpired, SubjectId = settledInBatchSubject, Title = "Expired", CreatedAtUtc = t2 },
            // In-batch urgent alert followed by MessageReceived -> stays urgent
            new() { AlertId = inBatchUrgentKeptId, MemberId = aliceId, Kind = AlertKind.RequestExpiring, SubjectId = messageKeepsUrgentSubject, Title = "Expiring", CreatedAtUtc = t1 },
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = messageKeepsUrgentSubject, Title = "Msg", CreatedAtUtc = t2 },
            // Out-of-order timestamps: urgent at t2 followed by settling alert at t1 < t2 -> stays urgent
            new() { AlertId = inBatchOutOfOrderUrgentId, MemberId = aliceId, Kind = AlertKind.RequestExpiring, SubjectId = outOfOrderSubject, Title = "Expiring later", CreatedAtUtc = t2 },
            new() { MemberId = aliceId, Kind = AlertKind.RequestExpired, SubjectId = outOfOrderSubject, Title = "Earlier", CreatedAtUtc = t1 },
            // Suppressed by existing unseen DB MessageReceived
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = unseenMsgSubject, Title = "Dup unseen", CreatedAtUtc = t2 },
            // Allowed because existing DB MessageReceived is seen, but second in same batch is suppressed
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = seenMsgSubject, Title = "First after seen", CreatedAtUtc = t1 },
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = seenMsgSubject, Title = "Second after seen", CreatedAtUtc = t2 },
            // Two MessageReceived in same batch with no DB prior -> only one inserted
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = newMsgSubject, Title = "First new msg", CreatedAtUtc = t1 },
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = newMsgSubject, Title = "Second new msg", CreatedAtUtc = t2 },
            // Duplicate AlertId already in DB -> ignored safely
            new() { AlertId = existingAlertId, MemberId = bobId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "Retry", CreatedAtUtc = t2 },
            // Duplicate AlertId within the same batch -> inserted once
            new() { AlertId = duplicateInBatchId, MemberId = bobId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "Once", CreatedAtUtc = t1 },
            new() { AlertId = duplicateInBatchId, MemberId = bobId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "Twice", CreatedAtUtc = t2 },
            // Departed/non-existent member -> not inserted
            new() { MemberId = departedMemberId, Kind = AlertKind.ListingRemoved, SubjectId = Guid.NewGuid(), Title = "Gone", CreatedAtUtc = t2 }
        ];

        await WithAsync<AlertInbox, bool>(async inbox =>
        {
            await inbox.ReceiveAsync(batch, CancellationToken.None);
            return true;
        });

        List<Alert> saved = await WithAsync<AlertsDbContext, List<Alert>>(db => db.Alerts.AsNoTracking().ToListAsync());
        Assert.False(saved.Single(a => a.Id == dbUrgentToSettleId).IsUrgent);
        Assert.True(saved.Single(a => a.Id == dbUrgentToKeepId).IsUrgent);
        Assert.False(saved.Single(a => a.Id == inBatchUrgentSettledId).IsUrgent);
        Assert.True(saved.Single(a => a.Id == inBatchUrgentKeptId).IsUrgent);
        Assert.True(saved.Single(a => a.Id == inBatchOutOfOrderUrgentId).IsUrgent);
        Assert.Single(saved, a => a.SubjectId == unseenMsgSubject && a.Kind == AlertKind.MessageReceived);
        Assert.Equal(2, saved.Count(a => a.SubjectId == seenMsgSubject && a.Kind == AlertKind.MessageReceived));
        Assert.Single(saved, a => a.SubjectId == newMsgSubject && a.Kind == AlertKind.MessageReceived);
        Assert.Single(saved, a => a.Id == existingAlertId);
        Assert.Single(saved, a => a.Id == duplicateInBatchId);
        Assert.DoesNotContain(saved, a => a.MemberId == departedMemberId);
    }

    [Fact]
    public async Task Should_ExecuteConstantRoundTrips_When_EditingAndDeletingListingWith50OpenRequests()
    {
        Guid aliceId = await MemberIdAsync("alice");
        Guid[] seekers = await SeedSeekersAndOpenRequestsAsync(aliceId, ListingId, ListingKind.Item, count: 50);

        using (var editCounter = new SqlCommandCounter())
        {
            using HttpResponseMessage edited = await SaveListingAsync("/details", title: "Updated Ladder", keepPhoto: true);
            Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
            // Constant round-trips instead of 1 + 3*50 = 151+
            Assert.InRange(editCounter.Commands.Count, 1, 20);
        }

        int changedAlerts = await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.ListingChanged && seekers.Contains(a.MemberId)));
        Assert.Equal(50, changedAlerts);

        using (var deleteCounter = new SqlCommandCounter())
        {
            using HttpResponseMessage deleted = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            // Constant round-trips instead of 1 + 6*50 = 301+
            Assert.InRange(deleteCounter.Commands.Count, 1, 20);
        }

        int closedRequests = await WithAsync<ExchangesDbContext, int>(db =>
            db.Requests.CountAsync(r => r.ListingId == ListingId && r.Status == RequestStatus.ListingRemoved));
        int removedAlerts = await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.ListingRemoved && seekers.Contains(a.MemberId)));
        Assert.Equal(50, closedRequests);
        Assert.Equal(50, removedAlerts);
    }

    [Fact]
    public async Task Should_CapAndBatchMinuteJobs_ForRequestsAndLoans()
    {
        Guid aliceId = await MemberIdAsync("alice");

        // 1. Requests.KeepTimeAsync: 50 due requests execute in constant SQL round-trips
        Guid[] requestSeekers = await SeedSeekersAndOpenRequestsAsync(
            aliceId, ListingId, ListingKind.Item, count: 50, expiresAt: Clock.GetUtcNow().AddMinutes(-5));

        // Expiry wins even when both branches return the very same request.
        await WithAsync<ExchangesDbContext, int>(db => db.Requests.Where(r => requestSeekers.Contains(r.SeekerId))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.RemindAtUtc, Clock.GetUtcNow().AddDays(-1))));

        using (var counter = new SqlCommandCounter())
        {
            await WithAsync<Requests, bool>(async requests =>
            {
                await requests.KeepTimeAsync(CancellationToken.None);
                return true;
            });
            // Each timer has a separate bounded lookup.
            Assert.Equal(2, counter.Commands.Count(cmd => cmd.Contains("FROM [exchanges].[Requests]") && cmd.Contains("TOP(")));
            Assert.InRange(counter.Commands.Count, 1, 10);
        }

        Assert.Equal(50, await WithAsync<ExchangesDbContext, int>(db =>
            db.Requests.CountAsync(r => r.Status == RequestStatus.Expired && requestSeekers.Contains(r.SeekerId))));
        Assert.Equal(50, await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.RequestExpired && requestSeekers.Contains(a.MemberId))));

        Assert.False(await WithAsync<AlertsDbContext, bool>(db =>
            db.Alerts.AnyAsync(a => a.Kind == AlertKind.RequestExpiring && requestSeekers.Contains(a.MemberId))));

        // 2. Requests.KeepTimeAsync enforces deterministic BatchSize cap
        int overCap = Requests.BatchSize + 10;
        await SeedSeekersAndOpenRequestsAsync(
            aliceId, ListingId, ListingKind.Item, count: overCap, expiresAt: Clock.GetUtcNow().AddMinutes(-5));

        await WithAsync<Requests, bool>(async requests =>
        {
            await requests.KeepTimeAsync(CancellationToken.None);
            return true;
        });

        Assert.Equal(10, await WithAsync<ExchangesDbContext, int>(db =>
            db.Requests.CountAsync(r => r.Status == RequestStatus.Open)));

        // 3. Loans.KeepTimeAsync: 50 due/overdue loans execute in constant SQL round-trips
        DateOnly today = await WithAsync<Loans, DateOnly>(loans => Task.FromResult(loans.Today));
        var loanIds = await SeedDueLoansAsync(aliceId, count: 50, today);
        await WithAsync<ExchangesDbContext, int>(db => db.Exchanges.Where(e => loanIds.Contains(e.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.RemindOn, today)));

        using (var loanCounter = new SqlCommandCounter())
        {
            await WithAsync<Loans, bool>(async loans =>
            {
                await loans.KeepTimeAsync(CancellationToken.None);
                return true;
            });
            Assert.Equal(2, loanCounter.Commands.Count(cmd => cmd.Contains("FROM [exchanges].[Exchanges]") && cmd.Contains("TOP(")));
            // Constant round-trips instead of 6*50..9*50 = 300..450+
            Assert.InRange(loanCounter.Commands.Count, 1, 10);
        }

        Assert.Equal(0, await WithAsync<ExchangesDbContext, int>(db =>
            db.Exchanges.CountAsync(e => e.Status == ExchangeStatus.OnLoan &&
                                         (e.RemindOn <= today || (e.DueOn < today && !e.IsOverdueAlertSent)))));

        Assert.Equal(25, await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.BorrowedOverdue && loanIds.Contains(a.SubjectId))));
        Assert.Equal(25, await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.LoanDueSoon && loanIds.Contains(a.SubjectId))));

        // 4. Loans.KeepTimeAsync enforces deterministic BatchSize cap
        await SeedDueLoansAsync(aliceId, count: Loans.BatchSize + 8, today);
        await WithAsync<Loans, bool>(async loans =>
        {
            await loans.KeepTimeAsync(CancellationToken.None);
            return true;
        });

        Assert.Equal(8, await WithAsync<ExchangesDbContext, int>(db =>
            db.Exchanges.CountAsync(e => e.Status == ExchangeStatus.OnLoan &&
                                         (e.RemindOn <= today || (e.DueOn < today && !e.IsOverdueAlertSent)))));
    }

    [Fact]
    public async Task Should_FallBackPerItem_When_BatchSaveHitsConcurrencyConflict()
    {
        Guid aliceId = await MemberIdAsync("alice");
        Guid[] seekers = await SeedSeekersAndOpenRequestsAsync(aliceId, ListingId, ListingKind.Item, count: 3);

        // Requests batch concurrency fallback: mutate one row out-of-band after loading the batch
        await WithAsync<IServiceProvider, bool>(async services =>
        {
            ExchangesDbContext db = services.GetRequiredService<ExchangesDbContext>();
            Requests requests = services.GetRequiredService<Requests>();
            List<ListingRequest> loaded = await db.Requests
                .Where(r => r.ListingId == ListingId && r.Status == RequestStatus.Open)
                .OrderBy(r => r.Id)
                .ToListAsync();
            Assert.Equal(3, loaded.Count);

            // Simulate concurrent modification of the first request in another context
            await WithAsync<ExchangesDbContext, int>(otherDb =>
                otherDb.Requests.Where(r => r.Id == loaded[0].Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, RequestStatus.Declined)));

            int saved = await requests.ChangeBatchAsync(
                loaded,
                request =>
                {
                    if (request.Status != RequestStatus.Open)
                        return false;
                    request.Status = RequestStatus.ListingRemoved;
                    db.OutgoingAlerts.Add(new OutgoingAlert
                    {
                        MemberId = request.SeekerId,
                        Kind = AlertKind.ListingRemoved,
                        SubjectId = request.Id,
                        Title = request.ListingTitle,
                        ActorId = request.SharerId,
                        CreatedAtUtc = Clock.GetUtcNow()
                    });
                    return true;
                },
                CancellationToken.None);
            Assert.Equal(2, saved);
            return true;
        });

        Assert.Equal(2, await WithAsync<ExchangesDbContext, int>(db =>
            db.Requests.CountAsync(r => r.ListingId == ListingId && r.Status == RequestStatus.ListingRemoved)));
        Assert.Equal(2, await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.ListingRemoved && seekers.Contains(a.MemberId))));

        // Loans batch concurrency fallback: mutate one loan out-of-band after loading the batch
        DateOnly today = await WithAsync<Loans, DateOnly>(loans => Task.FromResult(loans.Today));
        Guid[] loanIds = await SeedDueLoansAsync(aliceId, count: 3, today);

        await WithAsync<IServiceProvider, bool>(async services =>
        {
            ExchangesDbContext db = services.GetRequiredService<ExchangesDbContext>();
            ExchangeWriter writer = services.GetRequiredService<ExchangeWriter>();
            List<Exchange> loaded = await db.Exchanges.Include(e => e.Request)
                .Where(e => loanIds.Contains(e.Id))
                .OrderBy(e => e.Id)
                .ToListAsync();
            Assert.Equal(3, loaded.Count);

            await WithAsync<ExchangesDbContext, int>(otherDb =>
                otherDb.Exchanges.Where(e => e.Id == loaded[0].Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, ExchangeStatus.Completed)));

            int saved = await writer.ChangeBatchAsync(
                loaded,
                exchange =>
                {
                    exchange.RemindOn = null;
                    exchange.IsOverdueAlertSent = true;
                    writer.Alert(exchange, exchange.Request.SeekerId, AlertKind.LoanDueSoon);
                    return true;
                },
                CancellationToken.None);
            Assert.Equal(2, saved);
            return true;
        });

        Assert.Equal(2, await WithAsync<ExchangesDbContext, int>(db =>
            db.Exchanges.CountAsync(e => loanIds.Contains(e.Id) && e.IsOverdueAlertSent)));
    }

    [Fact]
    public async Task Should_RouteSingleAlertBatchToReceiveOneFastPath_WithoutUnionAllOrBatchOrPredicate()
    {
        Guid aliceId = await MemberIdAsync("alice");
        Guid subjectId = Guid.NewGuid();
        DateTimeOffset t0 = Clock.GetUtcNow();
        DateTimeOffset t1 = t0.AddMinutes(1);
        Guid urgentId = Guid.NewGuid();

        await WithAsync<AlertsDbContext, int>(db =>
        {
            db.Alerts.Add(new Alert
            {
                Id = urgentId,
                MemberId = aliceId,
                Kind = AlertKind.RequestExpiring,
                SubjectId = subjectId,
                Title = "Expiring",
                CreatedAtUtc = t0,
                IsUrgent = true
            });
            return db.SaveChangesAsync();
        });

        Guid deliveredId = Guid.NewGuid();
        List<OutgoingAlert> singleBatch =
        [
            new()
            {
                AlertId = deliveredId,
                MemberId = aliceId,
                Kind = AlertKind.RequestExpired,
                SubjectId = subjectId,
                Title = "Expired",
                CreatedAtUtc = t1
            }
        ];

        using var counter = new SqlCommandCounter();
        await WithAsync<AlertInbox, bool>(async inbox =>
        {
            await inbox.ReceiveAsync(singleBatch, CancellationToken.None);
            return true;
        });

        string[] alertCommands = [.. counter.Commands.Where(sql => sql.Contains("[alerts].[Alerts]", StringComparison.OrdinalIgnoreCase))];
        Assert.NotEmpty(alertCommands);
        Assert.DoesNotContain(alertCommands, sql => sql.Contains("UNION ALL", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(alertCommands, sql => sql.Contains(" OR ", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(alertCommands, sql => sql.Contains("UPDATE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(alertCommands, sql =>
            sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));

        List<Alert> saved = await WithAsync<AlertsDbContext, List<Alert>>(db =>
            db.Alerts.AsNoTracking().Where(a => a.MemberId == aliceId).ToListAsync());
        Assert.False(saved.Single(a => a.Id == urgentId).IsUrgent);
        Assert.Contains(saved, a => a.Id == deliveredId);
    }

    [Fact]
    public async Task Should_EmitActiveBranchUnionAllWithoutOrGuardsOrUnusedColumns_AndAvoidTrackerCollisions()
    {
        Guid aliceId = await MemberIdAsync("alice");
        Guid bobId = await MemberIdAsync("bob");
        Guid urgentSubject = Guid.NewGuid();
        Guid unseenMsgSubject = Guid.NewGuid();
        DateTimeOffset t0 = Clock.GetUtcNow();
        DateTimeOffset t2 = t0.AddMinutes(2);
        Guid existingUrgentId = Guid.NewGuid();

        await WithAsync<AlertsDbContext, int>(db =>
        {
            db.Alerts.AddRange(
                new Alert
                {
                    Id = existingUrgentId,
                    MemberId = aliceId,
                    Kind = AlertKind.RequestExpiring,
                    SubjectId = urgentSubject,
                    Title = "Existing urgent",
                    CreatedAtUtc = t0,
                    IsUrgent = true
                },
                new Alert
                {
                    Id = Guid.NewGuid(),
                    MemberId = aliceId,
                    Kind = AlertKind.MessageReceived,
                    SubjectId = unseenMsgSubject,
                    Title = "Existing unseen message",
                    CreatedAtUtc = t0,
                    IsSeen = false
                });
            return db.SaveChangesAsync();
        });

        // 3 active branches + existingUrgentId also present in candidateAlertIds (must not collide in ChangeTracker).
        Guid newBobAlertId = Guid.NewGuid();
        List<OutgoingAlert> allThreeBranches =
        [
            new() { MemberId = aliceId, Kind = AlertKind.RequestExpired, SubjectId = urgentSubject, Title = "Expired", CreatedAtUtc = t2 },
            new() { AlertId = existingUrgentId, MemberId = aliceId, Kind = AlertKind.RequestExpiring, SubjectId = urgentSubject, Title = "Retry urgent", CreatedAtUtc = t0 },
            new() { MemberId = aliceId, Kind = AlertKind.MessageReceived, SubjectId = unseenMsgSubject, Title = "Dup msg", CreatedAtUtc = t2 },
            new() { AlertId = newBobAlertId, MemberId = bobId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "Changed", CreatedAtUtc = t2 }
        ];

        using (var counter = new SqlCommandCounter())
        {
            await WithAsync<AlertInbox, bool>(async inbox =>
            {
                await inbox.ReceiveAsync(allThreeBranches, CancellationToken.None);
                return true;
            });

            string lookupSql = Assert.Single(counter.Commands, sql =>
                sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("[alerts].[Alerts]", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("UNION ALL", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(" OR ", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[Title]", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[ActorId]", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[IsUrgent] = CAST(1 AS bit)", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[IsSeen] = CAST(0 AS bit)", lookupSql, StringComparison.OrdinalIgnoreCase);
        }

        // 2 active branches only (settling + candidates, no MessageReceived) -> IsSeen branch omitted.
        List<OutgoingAlert> settlingAndCandidatesOnly =
        [
            new() { MemberId = aliceId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "One", CreatedAtUtc = t2 },
            new() { MemberId = bobId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "Two", CreatedAtUtc = t2 }
        ];

        using (var counter = new SqlCommandCounter())
        {
            await WithAsync<AlertInbox, bool>(async inbox =>
            {
                await inbox.ReceiveAsync(settlingAndCandidatesOnly, CancellationToken.None);
                return true;
            });

            string lookupSql = Assert.Single(counter.Commands, sql =>
                sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("[alerts].[Alerts]", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("UNION ALL", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(" OR ", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[IsSeen]", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[Title]", lookupSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[ActorId]", lookupSql, StringComparison.OrdinalIgnoreCase);
        }

        List<Alert> saved = await WithAsync<AlertsDbContext, List<Alert>>(db => db.Alerts.AsNoTracking().ToListAsync());
        Assert.False(saved.Single(a => a.Id == existingUrgentId).IsUrgent);
        Assert.Single(saved, a => a.SubjectId == unseenMsgSubject && a.Kind == AlertKind.MessageReceived);
        Assert.Contains(saved, a => a.Id == newBobAlertId);
    }

    [Fact]
    public async Task Should_CountAllUnseenAndGetFiveRecentAlerts_InOneOrderedSeek()
    {
        Guid memberId = await MemberIdAsync("alice");
        var now = Clock.GetUtcNow();
        var empty = await WithAsync<AlertInbox, (int Count, Alert[] Recent)>(
            inbox => inbox.GetUnseenSummaryAsync(memberId, 5, default));
        Assert.Equal(0, empty.Count);
        Assert.Empty(empty.Recent);
        string connection = await WithAsync<AlertsDbContext, string>(async db =>
        {
            for (int i = 0; i < 1000; i++)
                db.Alerts.Add(new Alert
                {
                    Id = Guid.Parse($"00000000-0000-0000-0000-{i:D12}"), MemberId = memberId,
                    SubjectId = Guid.NewGuid(), Title = $"Item {i}", CreatedAtUtc = now.AddSeconds(-(i / 2)),
                    Kind = AlertKind.ListingChanged, IsSeen = i % 2 == 0
                });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("UPDATE STATISTICS alerts.Alerts WITH FULLSCAN");
            return db.Database.GetConnectionString()!;
        });

        using (var counter = new SqlCommandCounter(currentFlowOnly: true))
        {
            var summary = await WithAsync<AlertInbox, (int Count, Alert[] Recent)>(
                inbox => inbox.GetUnseenSummaryAsync(memberId, 5, default));
            Assert.Equal(500, summary.Count);
            Assert.Equal(Enumerable.Range(0, 5).Select(i => $"Item {i}"), summary.Recent.Select(a => a.Title));
            Assert.All(summary.Recent, a => Assert.Null(a.ActorId));
            var query = Assert.Single(counter.CapturedCommands, c => c.CommandText.Contains("[alerts].[Alerts]"));
            var plan = await SqlReadPlan.CaptureAsync(connection, query);
            Assert.True(plan.Seeks("IX_Alerts_Recent"));
            Assert.False(plan.Sorts);
            output.WriteLine($"Alert summary logical reads for 1,000 alerts: {plan.LogicalReads}.");
        }
        await MeasureSummaryAsync(memberId);
        await WithAsync<AlertsDbContext, int>(db => db.Alerts.ExecuteUpdateAsync(u => u.SetProperty(a => a.IsSeen, true)));
        var seen = await WithAsync<AlertInbox, (int Count, Alert[] Recent)>(
            inbox => inbox.GetUnseenSummaryAsync(memberId, 5, default));
        Assert.Equal(0, seen.Count);
        Assert.Equal(5, seen.Recent.Length);
    }

    // Report timings separately from the deterministic round-trip and plan checks.
    private Task MeasureSummaryAsync(Guid memberId) => WithAsync<IServiceProvider, int>(async services =>
    {
        var db = services.GetRequiredService<AlertsDbContext>();
        var inbox = services.GetRequiredService<AlertInbox>();
        async Task SeparateAsync()
        {
            await db.Alerts.CountAsync(a => a.MemberId == memberId && !a.IsSeen);
            await db.Alerts.AsNoTracking().Where(a => a.MemberId == memberId)
                .OrderByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id).Take(5).ToListAsync();
        }

        Task CombinedAsync() => inbox.GetUnseenSummaryAsync(memberId, 5, default);
        await SeparateAsync();
        await CombinedAsync();
        double[] separate = new double[40], combined = new double[40];
        for (int i = 0; i < separate.Length; i++)
        {
            separate[i] = await TimeAsync(SeparateAsync);
            combined[i] = await TimeAsync(CombinedAsync);
        }

        output.WriteLine($"Alert summary p95, 40 warmed samples in ms: separate {separate.Order().ElementAt(37):F2}, " +
                         $"combined {combined.Order().ElementAt(37):F2}.");
        return 0;

        static async Task<double> TimeAsync(Func<Task> read)
        {
            long start = Stopwatch.GetTimestamp();
            await read();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    });

    [Fact]
    public async Task Should_UseIndexSeeksOnAlertsIndexes_When_QueryingPopulatedAlertsTable()
    {
        Guid aliceId = await MemberIdAsync("alice");
        Guid bobId = await MemberIdAsync("bob");
        DateTimeOffset now = Clock.GetUtcNow();

        // Populate alerts.Alerts with 5,000 historical rows across 200 members so SQL Server prefers index seeks over scans.
        string connStr = await WithAsync<AlertsDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        Guid[] members = [.. Enumerable.Range(0, 200).Select(_ => Guid.NewGuid())];
        Guid[] subjects = [.. Enumerable.Range(0, 200).Select(_ => Guid.NewGuid())];
        Guid urgentSubject = Guid.NewGuid();
        Guid unseenSubject = Guid.NewGuid();
        Guid existingId = Guid.NewGuid();

        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("MemberId", typeof(Guid));
        table.Columns.Add("Kind", typeof(int));
        table.Columns.Add("SubjectId", typeof(Guid));
        table.Columns.Add("Title", typeof(string));
        table.Columns.Add("ActorId", typeof(Guid));
        table.Columns.Add("CreatedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("IsUrgent", typeof(bool));
        table.Columns.Add("IsSeen", typeof(bool));

        for (int i = 0; i < 5_000; i++)
        {
            bool isUrgent = i % 101 == 0;
            bool isSeen = i % 53 != 0;
            int kind = isUrgent ? (int)AlertKind.RequestExpiring : (i % 53 == 0 ? (int)AlertKind.MessageReceived : (int)AlertKind.ListingChanged);
            table.Rows.Add(
                Guid.NewGuid(),
                members[i % members.Length],
                kind,
                subjects[i % subjects.Length],
                $"Historical alert {i} with realistic title payload",
                members[(i + 1) % members.Length],
                now.AddMinutes(-i - 10),
                isUrgent,
                isSeen);
        }

        table.Rows.Add(Guid.NewGuid(), aliceId, (int)AlertKind.RequestExpiring, urgentSubject, "Urgent", DBNull.Value, now.AddMinutes(-5), true, false);
        table.Rows.Add(Guid.NewGuid(), bobId, (int)AlertKind.MessageReceived, unseenSubject, "Unseen", DBNull.Value, now.AddMinutes(-4), false, false);
        table.Rows.Add(existingId, aliceId, (int)AlertKind.ListingChanged, Guid.NewGuid(), "Existing", DBNull.Value, now.AddMinutes(-3), false, true);

        await using (var conn = new SqlConnection(connStr))
        {
            await conn.OpenAsync();
            using var bulk = new SqlBulkCopy(conn) { DestinationTableName = "alerts.Alerts", BatchSize = 2_500 };
            foreach (DataColumn col in table.Columns)
                bulk.ColumnMappings.Add(col.ColumnName, col.ColumnName);
            await bulk.WriteToServerAsync(table);
            await using var statsCmd = new SqlCommand("UPDATE STATISTICS alerts.Alerts WITH FULLSCAN;", conn);
            await statsCmd.ExecuteNonQueryAsync();
        }

        List<OutgoingAlert> batch =
        [
            new() { MemberId = aliceId, Kind = AlertKind.RequestExpired, SubjectId = urgentSubject, Title = "Expired", CreatedAtUtc = now },
            new() { MemberId = members[0], Kind = AlertKind.RequestExpired, SubjectId = subjects[0], Title = "Expired 0", CreatedAtUtc = now },
            new() { MemberId = members[1], Kind = AlertKind.RequestExpired, SubjectId = subjects[1], Title = "Expired 1", CreatedAtUtc = now },
            new() { MemberId = members[2], Kind = AlertKind.RequestExpired, SubjectId = subjects[2], Title = "Expired 2", CreatedAtUtc = now },
            new() { MemberId = members[3], Kind = AlertKind.RequestExpired, SubjectId = subjects[3], Title = "Expired 3", CreatedAtUtc = now },
            new() { MemberId = bobId, Kind = AlertKind.MessageReceived, SubjectId = unseenSubject, Title = "Msg", CreatedAtUtc = now },
            new() { AlertId = existingId, MemberId = aliceId, Kind = AlertKind.ListingChanged, SubjectId = Guid.NewGuid(), Title = "Dup", CreatedAtUtc = now }
        ];

        using var counter = new SqlCommandCounter();
        await WithAsync<AlertInbox, bool>(async inbox =>
        {
            await inbox.ReceiveAsync(batch, CancellationToken.None);
            return true;
        });

        CapturedSqlCommand lookup = Assert.Single(counter.CapturedCommands, cmd =>
            cmd.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
            cmd.CommandText.Contains("[alerts].[Alerts]", StringComparison.OrdinalIgnoreCase));

        string planXml = "";
        await using (var conn = new SqlConnection(connStr))
        {
            await conn.OpenAsync();
            await using (var onCmd = new SqlCommand("SET STATISTICS XML ON;", conn))
                await onCmd.ExecuteNonQueryAsync();
            await using (var planCmd = new SqlCommand(lookup.CommandText, conn))
            {
                foreach ((string name, object? value, SqlDbType dbType, int size) in lookup.Parameters)
                    planCmd.Parameters.Add(name, dbType, size).Value = value ?? DBNull.Value;
                await using SqlDataReader reader = await planCmd.ExecuteReaderAsync();
                do
                {
                    while (await reader.ReadAsync())
                    {
                        if (reader.FieldCount == 1 && reader.GetName(0).Contains("Showplan", StringComparison.OrdinalIgnoreCase))
                            planXml = reader.GetString(0);
                    }
                }
                while (await reader.NextResultAsync());
            }
            await using (var offCmd = new SqlCommand("SET STATISTICS XML OFF;", conn))
                await offCmd.ExecuteNonQueryAsync();
        }

        Assert.False(string.IsNullOrEmpty(planXml));
        XDocument doc = XDocument.Parse(planXml);
        XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
        var ops = doc.Descendants(ns + "RelOp")
            .Where(op => op.Element(ns + "IndexScan") is not null)
            .Select(op => (
                PhysicalOp: op.Attribute("PhysicalOp")?.Value ?? "",
                Index: op.Element(ns + "IndexScan")?.Element(ns + "Object")?.Attribute("Index")?.Value ?? ""))
            .ToList();

        Assert.DoesNotContain(ops, op => op.PhysicalOp == "Clustered Index Scan" && op.Index == "[PK_Alerts]");
        Assert.Contains(ops, op => op.PhysicalOp == "Index Seek" && op.Index == "[IX_Alerts_Urgent]");
        // SQL Server may use either member-leading seek. The recent index also covers IsSeen and SubjectId.
        Assert.Contains(ops, op => op.PhysicalOp == "Index Seek" &&
            op.Index is "[IX_Alerts_Unseen]" or "[IX_Alerts_Recent]");
        Assert.Contains(ops, op => op.PhysicalOp == "Clustered Index Seek" && op.Index == "[PK_Alerts]");
    }

    private Task<Guid> MemberIdAsync(string accountId) =>
        WithAsync<MembersDbContext, Guid>(db =>
            db.Members.Where(m => m.AccountId == accountId).Select(m => m.Id).SingleAsync());

    private async Task<Guid[]> SeedSeekersAndOpenRequestsAsync(
        Guid sharerId, Guid listingId, ListingKind kind, int count, DateTimeOffset? expiresAt = null)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        DateTimeOffset expires = expiresAt ?? now.AddDays(7);
        Guid[] seekerIds = [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];

        await WithAsync<MembersDbContext, int>(db =>
        {
            db.Members.AddRange(seekerIds.Select((id, i) => new Member
            {
                Id = id,
                AccountId = $"seeker-{id:N}",
                DisplayName = $"Seeker {i}",
                JoinedAtUtc = now
            }));
            return db.SaveChangesAsync();
        });

        await WithAsync<ExchangesDbContext, int>(db =>
        {
            db.Requests.AddRange(seekerIds.Select(seekerId => new ListingRequest
            {
                Id = Guid.NewGuid(),
                ListingId = listingId,
                ListingKind = kind,
                ListingTitle = "Ladder",
                SharerId = sharerId,
                SeekerId = seekerId,
                Purpose = "Need it",
                Timing = "Weekend",
                CreatedAtUtc = now,
                ExpiresAtUtc = expires,
                RemindAtUtc = ListingRequest.ReminderFor(now, expires),
                Status = RequestStatus.Open
            }));
            return db.SaveChangesAsync();
        });

        return seekerIds;
    }

    private async Task<Guid[]> SeedDueLoansAsync(Guid sharerId, int count, DateOnly today)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        Guid[] loanIds = [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];
        Guid[] borrowerIds = [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];

        await WithAsync<MembersDbContext, int>(db =>
        {
            db.Members.AddRange(borrowerIds.Select((id, i) => new Member
            {
                Id = id,
                AccountId = $"borrower-{id:N}",
                DisplayName = $"Borrower {i}",
                JoinedAtUtc = now
            }));
            return db.SaveChangesAsync();
        });

        await WithAsync<ExchangesDbContext, int>(db =>
        {
            for (int i = 0; i < count; i++)
            {
                var exchange = new Exchange { Id = loanIds[i], Status = ExchangeStatus.Agreed };
                if (i % 2 == 0)
                {
                    // Overdue loan
                    exchange.HandOver(today.AddDays(-1), today.AddDays(-5));
                }
                else
                {
                    // Due-soon loan
                    exchange.HandOver(today.AddDays(1), today.AddDays(-3));
                    exchange.RemindOn = today;
                }

                exchange.MustUpdateListing = false;
                db.Requests.Add(new ListingRequest
                {
                    Id = loanIds[i],
                    ListingId = Guid.NewGuid(),
                    ListingKind = ListingKind.Item,
                    ListingTitle = $"Loan {i}",
                    SharerId = sharerId,
                    SeekerId = borrowerIds[i],
                    Purpose = "Borrow",
                    Timing = "Today",
                    CreatedAtUtc = now.AddDays(-5),
                    ExpiresAtUtc = now.AddDays(2),
                    Status = RequestStatus.Accepted,
                    Exchange = exchange
                });
            }

            return db.SaveChangesAsync();
        });

        return loanIds;
    }
}

[Collection(SqlServerCollection.Name)]
public sealed class ProduceHandoverBatchTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    protected override bool IsProduce => true;

    [Fact]
    public async Task Should_ExecuteConstantRoundTrips_When_CompletingProduceHandoverWith50UnansweredRequests()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        Guid terms = await AgreeOnAsync("Thanks");
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));

        Guid aliceId = await WithAsync<MembersDbContext, Guid>(db =>
            db.Members.Where(m => m.AccountId == "alice").Select(m => m.Id).SingleAsync());
        DateTimeOffset now = Clock.GetUtcNow();
        Guid[] seekers = [.. Enumerable.Range(0, 50).Select(_ => Guid.NewGuid())];

        await WithAsync<MembersDbContext, int>(db =>
        {
            db.Members.AddRange(seekers.Select((id, i) => new Member
            {
                Id = id,
                AccountId = $"produce-seeker-{id:N}",
                DisplayName = $"Produce Seeker {i}",
                JoinedAtUtc = now
            }));
            return db.SaveChangesAsync();
        });

        await WithAsync<ExchangesDbContext, int>(db =>
        {
            db.Requests.AddRange(seekers.Select(seekerId => new ListingRequest
            {
                Id = Guid.NewGuid(),
                ListingId = ListingId,
                ListingKind = ListingKind.Produce,
                ListingTitle = "Ladder",
                SharerId = aliceId,
                SeekerId = seekerId,
                Purpose = "Apples",
                Timing = "Today",
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddDays(7),
                Status = RequestStatus.Open
            }));
            return db.SaveChangesAsync();
        });

        using (var counter = new SqlCommandCounter())
        {
            Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
            // Constant round-trips instead of 1 + 6*50 = 301+
            Assert.InRange(counter.Commands.Count, 1, 30);
        }

        Assert.Equal(50, await WithAsync<ExchangesDbContext, int>(db =>
            db.Requests.CountAsync(r => r.ListingId == ListingId && r.Status == RequestStatus.ListingClosed)));
        Assert.Equal(50, await WithAsync<AlertsDbContext, int>(db =>
            db.Alerts.CountAsync(a => a.Kind == AlertKind.ListingClosed && seekers.Contains(a.MemberId))));
    }
}

/// <summary>Counts EF Core SQL commands executed during a test scope.</summary>
internal sealed record CapturedSqlCommand(
    string CommandText,
    IReadOnlyList<(string Name, object? Value, SqlDbType DbType, int Size)> Parameters);

internal sealed class SqlCommandCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly IDisposable _allSubscription;
    private readonly ConcurrentBag<IDisposable> _listenerSubscriptions = [];

    public ConcurrentQueue<string> Commands { get; } = [];
    public ConcurrentQueue<CapturedSqlCommand> CapturedCommands { get; } = [];

    private readonly AsyncLocal<bool>? _flow;

    public SqlCommandCounter(bool currentFlowOnly = false)
    {
        if (currentFlowOnly)
            _flow = new AsyncLocal<bool> { Value = true };
        _allSubscription = DiagnosticListener.AllListeners.Subscribe(this);
    }

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "Microsoft.EntityFrameworkCore")
            _listenerSubscriptions.Add(value.Subscribe(this));
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (_flow is { Value: false })
            return;
        if (value.Key == RelationalEventId.CommandExecuting.Name && value.Value is CommandEventData data)
        {
            Commands.Enqueue(data.Command.CommandText);
            if (data.Command is SqlCommand sqlCmd)
            {
                var parameters = sqlCmd.Parameters.Cast<SqlParameter>()
                    .Select(p => (p.ParameterName, (object?)p.Value, p.SqlDbType, p.Size))
                    .ToList();
                CapturedCommands.Enqueue(new CapturedSqlCommand(sqlCmd.CommandText, parameters));
            }
        }
    }

    public void OnError(Exception error) { }
    public void OnCompleted() { }

    public void Dispose()
    {
        if (_flow is not null)
            _flow.Value = false;
        _allSubscription.Dispose();
        foreach (IDisposable subscription in _listenerSubscriptions)
            subscription.Dispose();
    }
}
