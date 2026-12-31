using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CoopMarket.Api.UnitTests;

public sealed class QueryIndexSchemaTests
{
    private const string DummyConnectionString = "Server=.;Database=CoopMarketSchemaTest;Trusted_Connection=True;";

    [Fact]
    public void Should_DeclareExpectedIndexes_When_BuildingAlertsModel()
    {
        var options = new DbContextOptionsBuilder<AlertsDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new AlertsDbContext(options);

        IEntityType alert = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Alert))!;
        Dictionary<string, IIndex> indexes = alert.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        Assert.DoesNotContain("IX_Alerts_MemberId_CreatedAtUtc", indexes.Keys);

        IIndex urgent = Assert.Contains("IX_Alerts_Urgent", indexes);
        Assert.Equal(["MemberId", "CreatedAtUtc", "Id"], urgent.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([false, true, false], urgent.IsDescending);
        Assert.Equal("[IsUrgent] = 1", urgent.GetFilter());
        Assert.Equal(["SubjectId"], urgent.GetIncludeProperties());
        Assert.False(urgent.IsUnique);

        IIndex paged = Assert.Contains("IX_Alerts_MemberId_IsUrgent_CreatedAtUtc_Id", indexes);
        Assert.Equal(["MemberId", "IsUrgent", "CreatedAtUtc", "Id"], paged.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([false, false, true, false], paged.IsDescending);
        Assert.Null(paged.GetFilter());
        Assert.False(paged.IsUnique);

        IIndex unseen = Assert.Contains("IX_Alerts_Unseen", indexes);
        Assert.Equal(["MemberId"], unseen.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[IsSeen] = 0", unseen.GetFilter());
    }

    [Fact]
    public void Should_DeclareExpectedIndexes_When_BuildingExchangesModel()
    {
        var options = new DbContextOptionsBuilder<ExchangesDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new ExchangesDbContext(options);

        IModel model = db.GetService<IDesignTimeModel>().Model;
        IEntityType request = model.FindEntityType(typeof(ListingRequest))!;
        Dictionary<string, IIndex> requestIndexes = request.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        Assert.DoesNotContain("IX_Requests_SeekerId", requestIndexes.Keys);
        Assert.DoesNotContain("IX_Requests_SharerId", requestIndexes.Keys);

        IIndex uniqueOpen = Assert.Contains("IX_Requests_ListingId_SeekerId", requestIndexes);
        Assert.Equal(["ListingId", "SeekerId"], uniqueOpen.Properties.Select(p => p.Name).ToArray());
        Assert.True(uniqueOpen.IsUnique);
        Assert.Equal("[Status] = 0", uniqueOpen.GetFilter());

        IIndex listingStatus = Assert.Contains("IX_Requests_ListingId_Status", requestIndexes);
        Assert.Equal(["ListingId", "Status"], listingStatus.Properties.Select(p => p.Name).ToArray());
        Assert.False(listingStatus.IsUnique);
        Assert.Null(listingStatus.GetFilter());

        IIndex expires = Assert.Contains("IX_Requests_ExpiresAtUtc", requestIndexes);
        Assert.Equal(["ExpiresAtUtc"], expires.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[Status] = 0", expires.GetFilter());

        IIndex remindAt = Assert.Contains("IX_Requests_RemindAtUtc", requestIndexes);
        Assert.Equal(["RemindAtUtc"], remindAt.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[Status] = 0 AND [RemindAtUtc] IS NOT NULL", remindAt.GetFilter());

        IIndex seeker = Assert.Contains("IX_Requests_SeekerId_Status_CreatedAtUtc", requestIndexes);
        Assert.Equal(["SeekerId", "Status", "CreatedAtUtc"], seeker.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([false, false, true], seeker.IsDescending);
        Assert.Equal(["ListingId", "ExpiresAtUtc"], seeker.GetIncludeProperties());
        Assert.Null(seeker.GetFilter());

        IIndex sharer = Assert.Contains("IX_Requests_SharerId_Status_CreatedAtUtc", requestIndexes);
        Assert.Equal(["SharerId", "Status", "CreatedAtUtc"], sharer.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([false, false, true], sharer.IsDescending);
        Assert.Equal(["ListingId", "ExpiresAtUtc"], sharer.GetIncludeProperties());
        Assert.Null(sharer.GetFilter());

        IEntityType exchange = model.FindEntityType(typeof(Exchange))!;
        Dictionary<string, IIndex> exchangeIndexes = exchange.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex mustUpdate = Assert.Contains("IX_Exchanges_MustUpdateListing", exchangeIndexes);
        Assert.Equal(["MustUpdateListing"], mustUpdate.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[MustUpdateListing] = 1", mustUpdate.GetFilter());

        IIndex dueOn = Assert.Contains("IX_Exchanges_DueOn", exchangeIndexes);
        Assert.Equal(["DueOn"], dueOn.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[Status] = 4 AND [IsOverdueAlertSent] = 0", dueOn.GetFilter());

        IIndex remindOn = Assert.Contains("IX_Exchanges_RemindOn", exchangeIndexes);
        Assert.Equal(["RemindOn"], remindOn.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[Status] = 4 AND [RemindOn] IS NOT NULL", remindOn.GetFilter());

        IIndex closedBy = Assert.Contains("IX_Exchanges_ClosedById", exchangeIndexes);
        Assert.Equal(["ClosedById"], closedBy.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[ClosedById] IS NOT NULL", closedBy.GetFilter());
        Assert.False(closedBy.IsUnique);

        IIndex waitingPayouts = Assert.Single(
            model.FindEntityTypes(typeof(SharingPayment)).Single().GetIndexes(),
            i => i.Properties.Select(p => p.Name).SequenceEqual(["NextTransferAtUtc", "PaidAtUtc"]));
        Assert.Equal(
            "[Payment_PaidAtUtc] IS NOT NULL AND [Payment_TransferId] IS NULL AND [Status] IN (4, 5, 6)", waitingPayouts.GetFilter());
        // Without TransferId here, SQL Server reads the whole table instead.
        Assert.Equal(["TransferId", "NetCents", "RefundCents", "PlatformRefundCents"], waitingPayouts.GetIncludeProperties());

        IEntityType review = model.FindEntityType(typeof(Review))!;
        Dictionary<string, IIndex> reviewIndexes = review.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex reviewSubject = Assert.Contains("IX_Reviews_SubjectId_CreatedAtUtc", reviewIndexes);
        Assert.Equal(["SubjectId", "CreatedAtUtc"], reviewSubject.Properties.Select(p => p.Name).ToArray());
        Assert.Null(reviewSubject.GetFilter());
        Assert.False(reviewSubject.IsUnique);

        IIndex reviewAuthor = Assert.Contains("IX_Reviews_AuthorId_CreatedAtUtc", reviewIndexes);
        Assert.Equal(["AuthorId", "CreatedAtUtc"], reviewAuthor.Properties.Select(p => p.Name).ToArray());
        Assert.Null(reviewAuthor.GetFilter());
        Assert.False(reviewAuthor.IsUnique);

        IEntityType message = model.FindEntityType(typeof(ExchangeMessage))!;
        Dictionary<string, IIndex> messageIndexes = message.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex messageAuthor = Assert.Contains("IX_Messages_AuthorId", messageIndexes);
        Assert.Equal(["AuthorId"], messageAuthor.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[IsDeleted] = 0", messageAuthor.GetFilter());
        Assert.Equal(["ExchangeId"], messageAuthor.GetIncludeProperties());
        Assert.False(messageAuthor.IsUnique);
        IEntityType claim = model.FindEntityType(typeof(Claim))!;
        Dictionary<string, IIndex> claimIndexes = claim.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex openClaims = Assert.Contains("IX_Claims_OpenQueue", claimIndexes);
        Assert.Equal(["RaisedAtUtc", "Id"], openClaims.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("[ClosedAtUtc] IS NULL", openClaims.GetFilter());
        Assert.False(openClaims.IsUnique);

        IIndex closedClaims = Assert.Contains("IX_Claims_ClosedAtUtc", claimIndexes);
        Assert.Equal(["ClosedAtUtc", "Id"], closedClaims.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([true, false], closedClaims.IsDescending);
        Assert.Null(closedClaims.GetFilter());
        Assert.False(closedClaims.IsUnique);
    }

    [Fact]
    public void Should_IndexOrderListsInTheOrderInWhichTheyAreShown()
    {
        var options = new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new OrderingDbContext(options);

        IEntityType order = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Order))!;
        Dictionary<string, IIndex> indexes = order.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        // Without the number, SQL Server sorts every order of the member to show one page.
        IIndex bought = Assert.Contains("IX_Orders_BuyerId_PlacedAtUtc_Number", indexes);
        Assert.Equal(["BuyerId", "PlacedAtUtc", "Number"], bought.Properties.Select(p => p.Name).ToArray());
        IIndex sold = Assert.Contains("IX_Orders_BusinessId_PlacedAtUtc_Number", indexes);
        Assert.Equal(["BusinessId", "PlacedAtUtc", "Number"], sold.Properties.Select(p => p.Name).ToArray());
        Assert.DoesNotContain("IX_Orders_BuyerId_PlacedAtUtc", indexes.Keys);
        Assert.DoesNotContain("IX_Orders_BusinessId_PlacedAtUtc", indexes.Keys);
    }

    [Fact]
    public void Should_DeclareExpectedIndexes_When_BuildingModerationModel()
    {
        var options = new DbContextOptionsBuilder<ModerationDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new ModerationDbContext(options);

        IEntityType report = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Report))!;
        Dictionary<string, IIndex> reportIndexes = report.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex reporter = Assert.Contains("IX_Reports_ReporterId_ReportedAtUtc", reportIndexes);
        Assert.Equal(["ReporterId", "ReportedAtUtc"], reporter.Properties.Select(p => p.Name).ToArray());
        Assert.Null(reporter.GetFilter());
        Assert.False(reporter.IsUnique);
        IEntityType moderated = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ModerationCase))!;
        Dictionary<string, IIndex> indexes = moderated.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex openQueue = Assert.Contains("IX_Cases_OpenQueue", indexes);
        Assert.Equal(["Severity", "OpenedAtUtc", "Id"], openQueue.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([true, false, false], openQueue.IsDescending);
        Assert.Equal("[Outcome] IS NULL", openQueue.GetFilter());
        Assert.False(openQueue.IsUnique);

        IIndex closedQueue = Assert.Contains("IX_Cases_ClosedAtUtc", indexes);
        Assert.Equal(["ClosedAtUtc", "Id"], closedQueue.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([true, false], closedQueue.IsDescending);
        Assert.Equal(["Outcome"], closedQueue.GetIncludeProperties());
        Assert.Null(closedQueue.GetFilter());
        Assert.False(closedQueue.IsUnique);
    }

    [Fact]
    public void Should_EmitSargablePredicates_When_QueryingModerationCaseQueues()
    {
        var options = new DbContextOptionsBuilder<ModerationDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new ModerationDbContext(options);
        var cases = new Cases(db, null!, TimeProvider.System, null!);

        string openSql = cases.BuildQueueQuery(closed: false, moderatorId: null, page: 1).ToQueryString();
        Assert.Contains(".[Outcome] IS NULL", openSql, StringComparison.Ordinal);
        Assert.DoesNotContain("CASE WHEN", openSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", openSql, StringComparison.Ordinal);
        Assert.Contains(".[Severity] DESC", openSql, StringComparison.Ordinal);
        Assert.Contains(".[OpenedAtUtc]", openSql, StringComparison.Ordinal);

        string closedSql = cases.BuildQueueQuery(closed: true, moderatorId: Guid.NewGuid(), page: 1).ToQueryString();
        Assert.Contains(".[Outcome] IS NOT NULL AND ", closedSql, StringComparison.Ordinal);
        Assert.Contains(".[ClosedAtUtc] IS NOT NULL", closedSql, StringComparison.Ordinal);
        Assert.DoesNotContain("CASE WHEN", closedSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".[ClosedAtUtc] DESC", closedSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Should_EmitSargablePredicates_When_QueryingClaimQueues()
    {
        var options = new DbContextOptionsBuilder<ExchangesDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new ExchangesDbContext(options);
        var desk = new ClaimDesk(db, null!, null!, TimeProvider.System);

        string openSql = desk.BuildQueueQuery(isClosed: false, exceptMemberId: null, page: 1).ToQueryString();
        Assert.Contains(".[ClosedAtUtc] IS NULL", openSql, StringComparison.Ordinal);
        Assert.DoesNotContain("CASE WHEN", openSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", openSql, StringComparison.Ordinal);
        Assert.Contains(".[RaisedAtUtc]", openSql, StringComparison.Ordinal);

        string closedSql = desk.BuildQueueQuery(isClosed: true, exceptMemberId: Guid.NewGuid(), page: 1).ToQueryString();
        Assert.Contains(".[ClosedAtUtc] IS NOT NULL", closedSql, StringComparison.Ordinal);
        Assert.DoesNotContain("CASE WHEN", closedSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".[ClosedAtUtc] DESC", closedSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Should_DeclareCompositeVouchIndex_When_BuildingMembersModel()
    {
        var options = new DbContextOptionsBuilder<MembersDbContext>()
            .UseSqlServer(DummyConnectionString)
            .Options;
        using var db = new MembersDbContext(options);

        IEntityType vouch = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Vouch))!;
        Dictionary<string, IIndex> indexes = vouch.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);

        IIndex composite = Assert.Contains("IX_Vouches_SubjectId_CreatedAtUtc_AuthorId", indexes);
        Assert.Equal(["SubjectId", "CreatedAtUtc", "AuthorId"], composite.Properties.Select(p => p.Name).ToArray());
        Assert.Equal([false, true, false], composite.IsDescending);
        Assert.False(composite.IsUnique);
        Assert.Null(composite.GetFilter());
    }
}
