using System.Data;
using System.Data.Common;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Api.UnitTests;

public sealed class AffiliationsTests
{
    private const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Should_ReturnInvalidWithoutHittingDatabase_When_RequestAsyncGivenEmptyBusinessId()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        (Affiliations sut, CommerceDbContext db) = CreateSut(dbInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "Hello", CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Invalid, outcome.Kind);
        Assert.NotNull(outcome.Errors);
        Assert.Equal(["Choose a wholesaler."], outcome.Errors["businessId"]);
        Assert.DoesNotContain("note", outcome.Errors.Keys);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnInvalidWithoutHittingDatabase_When_RequestAsyncGivenNoteExceedingMaxLength()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        (Affiliations sut, CommerceDbContext db) = CreateSut(dbInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a', Affiliation.NoteMaxLength + 1),
            CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Invalid, outcome.Kind);
        Assert.NotNull(outcome.Errors);
        Assert.Equal([$"Enter a note of up to {Affiliation.NoteMaxLength} characters."], outcome.Errors["note"]);
        Assert.DoesNotContain("businessId", outcome.Errors.Keys);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnBothValidationErrorsWithoutHittingDatabase_When_RequestAsyncGivenEmptyBusinessIdAndLongNote()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        (Affiliations sut, CommerceDbContext db) = CreateSut(dbInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, new string('n', Affiliation.NoteMaxLength + 1),
            CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Invalid, outcome.Kind);
        Assert.NotNull(outcome.Errors);
        Assert.Contains("businessId", outcome.Errors.Keys);
        Assert.Contains("note", outcome.Errors.Keys);
        Assert.Equal(0, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_TrimNoteBeforeLengthCheckAndQueryDatabase_When_RequestAsyncGivenPaddedMaxLengthNote()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        (Affiliations sut, CommerceDbContext db) = CreateSut(dbInterceptor);
        await using CommerceDbContext _ = db;
        string paddedNote = $"  {new string('a', Affiliation.NoteMaxLength)}  ";

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            sut.RequestAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), paddedNote, CancellationToken.None));

        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_NormalizeWhitespaceNoteToNullAndQueryDatabase_When_RequestAsyncGivenOnlySpacesExceedingMaxLength()
    {
        var dbInterceptor = new RecordingDatabaseInterceptor();
        (Affiliations sut, CommerceDbContext db) = CreateSut(dbInterceptor);
        await using CommerceDbContext _ = db;

        await Assert.ThrowsAsync<DatabaseAccessInterceptedException>(() =>
            sut.RequestAsync(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string(' ', Affiliation.NoteMaxLength + 10),
                CancellationToken.None));

        Assert.Equal(1, dbInterceptor.DatabaseAttempts);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_RequestAsyncTargetWholesalerDoesNotExist()
    {
        var commandInterceptor = new ScriptedCommandInterceptor(CreateBusinessTargetTable());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "note", CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.NotFound, outcome.Kind);
    }

    [Fact]
    public async Task Should_ReturnConflict_When_RequestAsyncTargetsOwnBusiness()
    {
        Guid ownerId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateBusinessTargetTable((businessId, ownerId, "Own Farm")));
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            Guid.NewGuid(), ownerId, businessId, null, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Conflict, outcome.Kind);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_RequestAsyncTargetWholesalerIsSuspended()
    {
        Guid ownerId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        var members = new FakeMemberDirectory();
        members.Add(new MemberSummary(ownerId, "Suspended Owner", Area: null, IsSuspended: true));
        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateBusinessTargetTable((businessId, ownerId, "Farm")));
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor, members: members);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            Guid.NewGuid(), Guid.NewGuid(), businessId, null, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.NotFound, outcome.Kind);
    }

    [Fact]
    public async Task Should_TruncateAlertTitleAndSaveWithClockTime_When_RequestAsyncSucceedsWithLongBusinessName()
    {
        Guid affiliationId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        string longName = new('W', OutgoingAlert.DefaultTitleLimit + 25);
        var clock = new FakeTimeProvider(BaseTime);
        var members = new FakeMemberDirectory();
        members.Add(new MemberSummary(ownerId, "Active Owner", Area: null, IsSuspended: false));

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateBusinessTargetTable((businessId, ownerId, longName)),
            CreateSaveBatchDataSet(includeVersion: true, version: [1, 0, 0, 0, 0, 0, 0, 1], alertId: 42L),
            CreateEmptyOutgoingAlertsTable());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor, members, clock);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.RequestAsync(
            affiliationId, salespersonId, businessId, "  interested  ", CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Ok, outcome.Kind);
        Affiliation savedAffiliation = Assert.Single(db.Affiliations.Local);
        Assert.Equal("interested", savedAffiliation.Note);
        Assert.Equal(BaseTime, savedAffiliation.RequestedAtUtc);
        OutgoingAlert savedAlert = Assert.Single(db.OutgoingAlerts.Local);
        Assert.Equal(AlertKind.AffiliationRequested, savedAlert.Kind);
        Assert.Equal(ownerId, savedAlert.MemberId);
        Assert.Equal(salespersonId, savedAlert.ActorId);
        Assert.Equal(affiliationId, savedAlert.SubjectId);
        Assert.Equal(BaseTime, savedAlert.CreatedAtUtc);
        Assert.Equal(OutgoingAlert.DefaultTitleLimit, savedAlert.Title.Length);
        Assert.Equal(new string('W', OutgoingAlert.DefaultTitleLimit), savedAlert.Title);
    }

    [Fact]
    public async Task Should_EscapeLikeWildcardsInQueryParameter_When_FindWholesalersAsyncGivenSpecialCharacters()
    {
        var commandInterceptor = new ScriptedCommandInterceptor(CreateWholesalerPageTable());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        (IReadOnlyList<WholesalerDirectoryItem> wholesalers, bool hasMore) = await sut.FindWholesalersAsync(
            Guid.NewGuid(), @"  100%_\[farm]  ", page: 1, CancellationToken.None);

        Assert.Empty(wholesalers);
        Assert.False(hasMore);
        RecordedCommand command = Assert.Single(commandInterceptor.Commands);
        Assert.Contains(@"%100\%\_\\\[farm]%", command.ParameterValues.OfType<string>());
    }

    [Fact]
    public async Task Should_MapAndOrderPendingAndActiveItemsWithSalespersonNames_When_GetForWholesalerAsyncReturnsRows()
    {
        Guid wholesalerId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid spNamed = Guid.NewGuid();
        Guid spMissing = Guid.NewGuid();
        Guid pendingOlder = Guid.Parse("00000000-0000-0000-0000-000000000002");
        Guid pendingNewer = Guid.Parse("00000000-0000-0000-0000-000000000001");
        Guid activeOlder = Guid.Parse("00000000-0000-0000-0000-000000000004");
        Guid activeNewer = Guid.Parse("00000000-0000-0000-0000-000000000003");

        var members = new FakeMemberDirectory();
        members.Add(new MemberSummary(spNamed, "Alice Sales", Area: null));

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateWholesalerProfileTable((businessId, "Valley Foods", true)),
            CreateWholesalerAffiliationRowsTable(
                (pendingOlder, spMissing, AffiliationStatus.Pending, "older", BaseTime, null),
                (pendingNewer, spNamed, AffiliationStatus.Pending, "newer", BaseTime.AddMinutes(5), null),
                (activeOlder, spMissing, AffiliationStatus.Accepted, null, BaseTime, BaseTime.AddMinutes(10)),
                (activeNewer, spNamed, AffiliationStatus.Accepted, "active", BaseTime, BaseTime.AddMinutes(20))));
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor, members: members);
        await using CommerceDbContext _ = db;

        WholesalerAffiliationsSnapshot snapshot = await sut.GetForWholesalerAsync(wholesalerId, CancellationToken.None);

        Assert.Equal(businessId, snapshot.BusinessId);
        Assert.Equal("Valley Foods", snapshot.BusinessName);
        Assert.True(snapshot.IsBusinessComplete);

        Assert.Equal([pendingNewer, pendingOlder], snapshot.Pending.Select(item => item.Id));
        Assert.Equal("Alice Sales", snapshot.Pending[0].SalespersonName);
        Assert.Equal("newer", snapshot.Pending[0].Note);
        Assert.Null(snapshot.Pending[1].SalespersonName);

        Assert.Equal([activeNewer, activeOlder], snapshot.Active.Select(item => item.Id));
        Assert.Equal("Alice Sales", snapshot.Active[0].SalespersonName);
        Assert.Equal(BaseTime.AddMinutes(20), snapshot.Active[0].DecidedAtUtc);
        Assert.Null(snapshot.Active[1].SalespersonName);
    }

    [Theory]
    [InlineData(true, AffiliationStatus.Accepted, AlertKind.AffiliationAccepted)]
    [InlineData(false, AffiliationStatus.Declined, AlertKind.AffiliationDeclined)]
    public async Task Should_UpdateStatusAndQueueTruncatedAlert_When_DecideAsyncSucceeds(
        bool accept, AffiliationStatus expectedStatus, AlertKind expectedAlertKind)
    {
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid wholesalerId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();
        string longBusinessName = new('B', OutgoingAlert.DefaultTitleLimit + 10);
        var clock = new FakeTimeProvider(BaseTime);

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, AffiliationStatus.Pending),
            CreateBusinessNameTable(longBusinessName),
            CreateSaveBatchDataSet(includeVersion: true, version: [2, 0, 0, 0, 0, 0, 0, 1], alertId: 7L),
            CreateEmptyOutgoingAlertsTable());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor, clock: clock);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.DecideAsync(affiliationId, wholesalerId, accept, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Ok, outcome.Kind);
        Affiliation updated = Assert.Single(db.Affiliations.Local);
        Assert.Equal(expectedStatus, updated.Status);
        Assert.Equal(BaseTime, updated.DecidedAtUtc);
        OutgoingAlert alert = Assert.Single(db.OutgoingAlerts.Local);
        Assert.Equal(salespersonId, alert.MemberId);
        Assert.Equal(wholesalerId, alert.ActorId);
        Assert.Equal(expectedAlertKind, alert.Kind);
        Assert.Equal(BaseTime, alert.CreatedAtUtc);
        Assert.Equal(new string('B', OutgoingAlert.DefaultTitleLimit), alert.Title);
    }

    [Fact]
    public async Task Should_UseEmptyAlertTitle_When_DecideAsyncBusinessRowIsMissing()
    {
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid wholesalerId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();
        var clock = new FakeTimeProvider(BaseTime);

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, AffiliationStatus.Pending),
            CreateBusinessNameTable(businessName: null),
            CreateSaveBatchDataSet(includeVersion: true, version: [2, 0, 0, 0, 0, 0, 0, 1], alertId: 8L),
            CreateEmptyOutgoingAlertsTable());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor, clock: clock);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.DecideAsync(affiliationId, wholesalerId, accept: true, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Ok, outcome.Kind);
        OutgoingAlert alert = Assert.Single(db.OutgoingAlerts.Local);
        Assert.Equal("", alert.Title);
    }

    [Fact]
    public async Task Should_ClearChangeTrackerAndReturnConflict_When_DecideAsyncHitsConcurrencyException()
    {
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid wholesalerId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, AffiliationStatus.Pending),
            CreateBusinessNameTable("Valley Foods"),
            CreateConcurrencyConflictDataSet());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.DecideAsync(affiliationId, wholesalerId, accept: true, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Conflict, outcome.Kind);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_EndAsyncAffiliationDoesNotExist()
    {
        var commandInterceptor = new ScriptedCommandInterceptor(CreateEmptyAffiliationEntityTable());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.EndAsync(
            Guid.NewGuid(), Guid.NewGuid(), CommerceRole.Wholesaler, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.NotFound, outcome.Kind);
    }

    [Theory]
    [InlineData("Wholesaler", false, AffiliationStatus.Accepted, "Forbidden")]
    [InlineData("Wholesaler", true, AffiliationStatus.Pending, "Conflict")]
    [InlineData("Wholesaler", true, AffiliationStatus.Declined, "Conflict")]
    [InlineData("Wholesaler", true, AffiliationStatus.Ended, "Conflict")]
    [InlineData("Salesperson", false, AffiliationStatus.Accepted, "Forbidden")]
    [InlineData("Salesperson", true, AffiliationStatus.Declined, "Conflict")]
    [InlineData("Salesperson", true, AffiliationStatus.Ended, "Conflict")]
    [InlineData("Retailer", true, AffiliationStatus.Accepted, "Forbidden")]
    public async Task Should_EnforceRoleAndStatusRules_When_EndAsyncGivenDisallowedActorOrStatus(
        string activeRoleName, bool matchingActor, AffiliationStatus status, string expectedOutcomeName)
    {
        CommerceRole activeRole = Enum.Parse<CommerceRole>(activeRoleName);
        AffiliationOutcomeKind expectedOutcome = Enum.Parse<AffiliationOutcomeKind>(expectedOutcomeName);
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid wholesalerId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();
        Guid actorId = !matchingActor
            ? Guid.NewGuid()
            : activeRole == CommerceRole.Wholesaler ? wholesalerId : salespersonId;

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, status));
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.EndAsync(affiliationId, actorId, activeRole, CancellationToken.None);

        Assert.Equal(expectedOutcome, outcome.Kind);
        Assert.Empty(db.OutgoingAlerts.Local);
    }

    [Theory]
    [InlineData("Wholesaler", AffiliationStatus.Accepted, AlertKind.AffiliationEndedByWholesaler)]
    [InlineData("Salesperson", AffiliationStatus.Accepted, AlertKind.AffiliationEndedBySalesperson)]
    [InlineData("Salesperson", AffiliationStatus.Pending, AlertKind.AffiliationEndedBySalesperson)]
    public async Task Should_EndAffiliationAndNotifyCounterparty_When_EndAsyncGivenAllowedRoleAndStatus(
        string activeRoleName, AffiliationStatus initialStatus, AlertKind expectedAlertKind)
    {
        CommerceRole activeRole = Enum.Parse<CommerceRole>(activeRoleName);
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid wholesalerId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();
        Guid actorId = activeRole == CommerceRole.Wholesaler ? wholesalerId : salespersonId;
        Guid expectedRecipientId = activeRole == CommerceRole.Wholesaler ? salespersonId : wholesalerId;
        var clock = new FakeTimeProvider(BaseTime);

        DataSet[] responses = initialStatus == AffiliationStatus.Accepted
            ? [
                CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, initialStatus),
                CreateEmptyTerritoryAssignmentsTable(),
                CreateBusinessNameTable("Valley Foods"),
                CreateSaveBatchDataSet(includeVersion: true, version: [3, 0, 0, 0, 0, 0, 0, 1], alertId: 9L),
                CreateEmptyOutgoingAlertsTable()
            ]
            : [
                CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, initialStatus),
                CreateBusinessNameTable("Valley Foods"),
                CreateSaveBatchDataSet(includeVersion: true, version: [3, 0, 0, 0, 0, 0, 0, 1], alertId: 9L),
                CreateEmptyOutgoingAlertsTable()
            ];
        var commandInterceptor = new ScriptedCommandInterceptor(responses);
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor, clock: clock);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.EndAsync(affiliationId, actorId, activeRole, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Ok, outcome.Kind);
        Affiliation ended = Assert.Single(db.Affiliations.Local);
        Assert.Equal(AffiliationStatus.Ended, ended.Status);
        Assert.Equal(BaseTime, ended.EndedAtUtc);
        Assert.Equal(actorId, ended.EndedByMemberId);
        OutgoingAlert alert = Assert.Single(db.OutgoingAlerts.Local);
        Assert.Equal(expectedRecipientId, alert.MemberId);
        Assert.Equal(actorId, alert.ActorId);
        Assert.Equal(expectedAlertKind, alert.Kind);
        Assert.Equal("Valley Foods", alert.Title);
        Assert.Equal(BaseTime, alert.CreatedAtUtc);
    }

    [Fact]
    public async Task Should_ClearChangeTrackerAndReturnConflict_When_EndAsyncHitsConcurrencyException()
    {
        Guid affiliationId = Guid.NewGuid();
        Guid businessId = Guid.NewGuid();
        Guid wholesalerId = Guid.NewGuid();
        Guid salespersonId = Guid.NewGuid();

        var commandInterceptor = new ScriptedCommandInterceptor(
            CreateAffiliationEntityTable(affiliationId, businessId, wholesalerId, salespersonId, AffiliationStatus.Accepted),
            CreateEmptyTerritoryAssignmentsTable(),
            CreateBusinessNameTable("Valley Foods"),
            CreateConcurrencyConflictDataSet());
        (Affiliations sut, CommerceDbContext db) = CreateScriptedSut(commandInterceptor);
        await using CommerceDbContext _ = db;

        AffiliationOutcome outcome = await sut.EndAsync(
            affiliationId, wholesalerId, CommerceRole.Wholesaler, CancellationToken.None);

        Assert.Equal(AffiliationOutcomeKind.Conflict, outcome.Kind);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private static (Affiliations Sut, CommerceDbContext Db) CreateSut(
        RecordingDatabaseInterceptor interceptor, FakeMemberDirectory? members = null, FakeTimeProvider? clock = null)
    {
        DbContextOptions<CommerceDbContext> options = new DbContextOptionsBuilder<CommerceDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptor)
            .Options;
        var db = new CommerceDbContext(options);
        var alertSender = new AlertSender<CommerceDbContext>(db, null!, NullLogger<AlertSender<CommerceDbContext>>.Instance);
        var sut = new Affiliations(db, members ?? new FakeMemberDirectory(), alertSender, clock ?? new FakeTimeProvider(BaseTime));
        return (sut, db);
    }

    private static (Affiliations Sut, CommerceDbContext Db) CreateScriptedSut(
        ScriptedCommandInterceptor commandInterceptor, FakeMemberDirectory? members = null, FakeTimeProvider? clock = null)
    {
        DbContextOptions<CommerceDbContext> options = new DbContextOptionsBuilder<CommerceDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(new SuppressingConnectionInterceptor(), new SuppressingTransactionInterceptor(), commandInterceptor)
            .Options;
        var db = new CommerceDbContext(options);
        var alertSender = new AlertSender<CommerceDbContext>(db, null!, NullLogger<AlertSender<CommerceDbContext>>.Instance);
        var sut = new Affiliations(db, members ?? new FakeMemberDirectory(), alertSender, clock ?? new FakeTimeProvider(BaseTime));
        return (sut, db);
    }

    private static DataSet CreateBusinessTargetTable(params (Guid Id, Guid OwnerMemberId, string Name)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("OwnerMemberId", typeof(Guid));
        table.Columns.Add("Name", typeof(string));
        foreach ((Guid id, Guid ownerMemberId, string name) in rows)
            table.Rows.Add(id, ownerMemberId, name);
        return Wrap(table);
    }

    private static DataSet CreateWholesalerPageTable(params (Guid Id, string Name, string Place)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Place", typeof(string));
        foreach ((Guid id, string name, string place) in rows)
            table.Rows.Add(id, name, place);
        return Wrap(table);
    }

    private static DataSet CreateWholesalerProfileTable(params (Guid Id, string Name, bool IsComplete)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("IsComplete", typeof(bool));
        foreach ((Guid id, string name, bool isComplete) in rows)
            table.Rows.Add(id, name, isComplete);
        return Wrap(table);
    }

    private static DataSet CreateWholesalerAffiliationRowsTable(
        params (Guid Id, Guid SalespersonMemberId, AffiliationStatus Status, string? Note, DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("SalespersonMemberId", typeof(Guid));
        table.Columns.Add("Status", typeof(int));
        table.Columns.Add(new DataColumn("Note", typeof(string)) { AllowDBNull = true });
        table.Columns.Add("RequestedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add(new DataColumn("DecidedAtUtc", typeof(DateTimeOffset)) { AllowDBNull = true });
        foreach ((Guid id, Guid spId, AffiliationStatus status, string? note, DateTimeOffset requestedAtUtc, DateTimeOffset? decidedAtUtc) in rows)
            table.Rows.Add(id, spId, (int)status, (object?)note ?? DBNull.Value, requestedAtUtc, (object?)decidedAtUtc ?? DBNull.Value);
        return Wrap(table);
    }

    private static DataSet CreateEmptyAffiliationEntityTable() => Wrap(NewAffiliationEntityTable());

    private static DataSet CreateAffiliationEntityTable(
        Guid id, Guid businessId, Guid wholesalerMemberId, Guid salespersonMemberId, AffiliationStatus status)
    {
        DataTable table = NewAffiliationEntityTable();
        table.Rows.Add(
            id,
            businessId,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            BaseTime.AddHours(-1),
            salespersonMemberId,
            (int)status,
            new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 },
            wholesalerMemberId);
        return Wrap(table);
    }

    private static DataTable NewAffiliationEntityTable()
    {
        // Alphabetical column order matches EF Core's SQL Server entity materialization order for Affiliation.
        var table = new DataTable();
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("BusinessId", typeof(Guid));
        table.Columns.Add(new DataColumn("DecidedAtUtc", typeof(DateTimeOffset)) { AllowDBNull = true });
        table.Columns.Add(new DataColumn("EndedAtUtc", typeof(DateTimeOffset)) { AllowDBNull = true });
        table.Columns.Add(new DataColumn("EndedByMemberId", typeof(Guid)) { AllowDBNull = true });
        table.Columns.Add(new DataColumn("Note", typeof(string)) { AllowDBNull = true });
        table.Columns.Add("RequestedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("SalespersonMemberId", typeof(Guid));
        table.Columns.Add("Status", typeof(int));
        table.Columns.Add("Version", typeof(byte[]));
        table.Columns.Add("WholesalerMemberId", typeof(Guid));
        return table;
    }

    private static DataSet CreateBusinessNameTable(string? businessName)
    {
        var table = new DataTable();
        table.Columns.Add("Name", typeof(string));
        if (businessName is not null)
            table.Rows.Add(businessName);
        return Wrap(table);
    }

    private static DataSet CreateSaveBatchDataSet(bool includeVersion, byte[] version, long alertId)
    {
        var dataSet = new DataSet();
        if (includeVersion)
        {
            var versionTable = new DataTable();
            versionTable.Columns.Add("Version", typeof(byte[]));
            versionTable.Rows.Add(version);
            dataSet.Tables.Add(versionTable);
        }

        var alertIdTable = new DataTable();
        alertIdTable.Columns.Add("Id", typeof(long));
        alertIdTable.Rows.Add(alertId);
        dataSet.Tables.Add(alertIdTable);
        return dataSet;
    }

    private static DataSet CreateConcurrencyConflictDataSet()
    {
        var dataSet = new DataSet();
        var emptyVersionTable = new DataTable();
        emptyVersionTable.Columns.Add("Version", typeof(byte[]));
        dataSet.Tables.Add(emptyVersionTable);

        var alertIdTable = new DataTable();
        alertIdTable.Columns.Add("Id", typeof(long));
        dataSet.Tables.Add(alertIdTable);
        return dataSet;
    }

    private static DataSet CreateEmptyOutgoingAlertsTable()
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(long));
        table.Columns.Add(new DataColumn("ActorId", typeof(Guid)) { AllowDBNull = true });
        table.Columns.Add("AlertId", typeof(Guid));
        table.Columns.Add("CreatedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add(new DataColumn("Kind", typeof(int)) { AllowDBNull = true });
        table.Columns.Add("MemberId", typeof(Guid));
        table.Columns.Add("SubjectId", typeof(Guid));
        table.Columns.Add("Title", typeof(string));
        return Wrap(table);
    }

    private static DataSet Wrap(DataTable table)
    {
        var dataSet = new DataSet();
        dataSet.Tables.Add(table);
        return dataSet;
    }

    private sealed class DatabaseAccessInterceptedException() : InvalidOperationException("Intercepted database access.");

    private sealed class RecordingDatabaseInterceptor : DbConnectionInterceptor
    {
        private int _databaseAttempts;

        public int DatabaseAttempts => Volatile.Read(ref _databaseAttempts);

        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new DatabaseAccessInterceptedException();
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new DatabaseAccessInterceptedException();
        }
    }

    private sealed class SuppressingConnectionInterceptor : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
            InterceptionResult.Suppress();

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());
    }

    private sealed class SuppressingTransactionInterceptor : DbTransactionInterceptor
    {
        public override InterceptionResult<DbTransaction> TransactionStarting(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result) =>
            InterceptionResult<DbTransaction>.SuppressWithResult(new FakeDbTransaction(connection));

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<DbTransaction>.SuppressWithResult(new FakeDbTransaction(connection)));
    }

    private sealed class FakeDbTransaction(DbConnection connection) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => connection;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private static DataSet CreateEmptyTerritoryAssignmentsTable()
    {
        var table = new DataTable();
        table.Columns.Add("TerritoryId", typeof(Guid));
        table.Columns.Add("SalespersonMemberId", typeof(Guid));
        table.Columns.Add("AssignedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("AssignedByMemberId", typeof(Guid));
        table.Columns.Add("WholesalerBusinessId", typeof(Guid));
        var set = new DataSet();
        set.Tables.Add(table);
        return set;
    }

    private sealed record RecordedCommand(string CommandText, object?[] ParameterValues);

    private sealed class ScriptedCommandInterceptor(params DataSet[] responses) : DbCommandInterceptor
    {
        private readonly Queue<DataSet> _responses = new(responses);

        public List<RecordedCommand> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
            InterceptionResult<DbDataReader>.SuppressWithResult(DequeueReader(command));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(DequeueReader(command)));

        private DbDataReader DequeueReader(DbCommand command)
        {
            object?[] parameterValues = [.. command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value)];
            Commands.Add(new RecordedCommand(command.CommandText, parameterValues));
            DataSet next = _responses.Dequeue();
            return next.CreateDataReader();
        }
    }

    private sealed class FakeMemberDirectory : IMemberDirectory
    {
        private readonly Dictionary<Guid, MemberSummary> _members = [];

        public void Add(MemberSummary member) => _members[member.Id] = member;

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(_members.GetValueOrDefault(id));

        public Task<Dictionary<Guid, string>> FindNamesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            Dictionary<Guid, string> found = [];
            foreach (Guid id in ids)
                if (_members.TryGetValue(id, out MemberSummary? member))
                    found[id] = member.DisplayName;
            return Task.FromResult(found);
        }

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult<MemberSummary?>(null);
    }
}
