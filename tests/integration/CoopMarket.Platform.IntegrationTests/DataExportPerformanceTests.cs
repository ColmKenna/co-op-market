using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Measures and guards SQL query counts and parallel execution during member data export.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class DataExportPerformanceTests(SqlServerFixture sqlServer, ITestOutputHelper output)
    : BorrowedLadderTests(sqlServer)
{
    private readonly SqlRecordingInterceptor _sql = new();

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        AddInterceptor<MembersDbContext>(services);
        AddInterceptor<SharingDbContext>(services);
        AddInterceptor<ExchangesDbContext>(services);
        AddInterceptor<AlertsDbContext>(services);
        AddInterceptor<ModerationDbContext>(services);
        AddInterceptor<CommerceDbContext>(services);
        AddInterceptor<CatalogueDbContext>(services);
        AddInterceptor<OrderingDbContext>(services);
    }

    private void AddInterceptor<TContext>(IServiceCollection services) where TContext : DbContext =>
        services.AddSingleton<IDbContextOptionsConfiguration<TContext>>(
            new InterceptorConfiguration<TContext>(_sql));

    [Fact]
    public async Task Should_BatchNameLookupsAndSkipEmptyParentQueries_During_PrepareAsync()
    {
        HttpClient dan = await SignInAsync("dan", "Dan");
        HttpClient eve = await SignInAsync("eve", "Eve");
        Guid alice = await MemberIdAsync(Alice);
        Guid bob = await MemberIdAsync(Bob);
        Guid carol = await MemberIdAsync(Carol);
        Guid danId = await MemberIdAsync(dan);
        Guid eveId = await MemberIdAsync(eve);

        await ArrangeRichMultiModuleDataAsync(alice, bob, carol, danId);

        // Warm up EF Core query plans before measuring.
        await WithAsync<DataExporter, PreparedExport>(
            exporter => exporter.PrepareAsync(new ExportedMember(alice, "alice"), CancellationToken.None));

        // 1. Measure rich multi-module member with simulated remote sign-in latency.
        _sql.Reset();
        SignInServer.Delay = Task.Delay(150);
        var sw = Stopwatch.StartNew();
        await WithAsync<DataExporter, PreparedExport>(
            exporter => exporter.PrepareAsync(new ExportedMember(alice, "alice"), CancellationToken.None));
        sw.Stop();
        SignInServer.Delay = Task.CompletedTask;

        string[] richCommands = _sql.Snapshot();
        int richNameLookups = richCommands.Count(IsNameLookupQuery);
        output.WriteLine($"RICH_MEMBER: total_sql={richCommands.Length}, name_lookups={richNameLookups}, elapsed_ms={sw.ElapsedMilliseconds}");
        // 1 batched FindExportedNamesAsync query during export + 1 lookup inside AlertSender.DeliverAsync.
        Assert.Equal(2, richNameLookups);

        // 2. Measure empty member (no listings, requests, claims, alerts, roles).
        _sql.Reset();
        await WithAsync<DataExporter, PreparedExport>(
            exporter => exporter.PrepareAsync(new ExportedMember(eveId, "eve"), CancellationToken.None));

        string[] emptyCommands = _sql.Snapshot();
        int emptyNameLookups = emptyCommands.Count(IsNameLookupQuery);
        int emptySharingPhotos = emptyCommands.Count(sql => sql.Contains("[sharing].[Photos]", StringComparison.OrdinalIgnoreCase));
        int emptyMessages = emptyCommands.Count(sql => sql.Contains("[exchanges].[Messages]", StringComparison.OrdinalIgnoreCase));
        int emptyClaims = emptyCommands.Count(sql => sql.Contains("[exchanges].[Claims]", StringComparison.OrdinalIgnoreCase));
        int emptyClaimPhotos = emptyCommands.Count(sql => sql.Contains("[exchanges].[ClaimPhotos]", StringComparison.OrdinalIgnoreCase));
        output.WriteLine(
            $"EMPTY_MEMBER: total_sql={emptyCommands.Length}, name_lookups={emptyNameLookups}, " +
            $"sharing_photos={emptySharingPhotos}, messages={emptyMessages}, claims={emptyClaims}, claim_photos={emptyClaimPhotos}");

        // 0 export name lookups (no other members referenced) + 1 lookup inside AlertSender.DeliverAsync.
        Assert.Equal(1, emptyNameLookups);
        Assert.Equal(0, emptySharingPhotos);
        Assert.Equal(0, emptyMessages);
        Assert.Equal(0, emptyClaims);
        Assert.Equal(0, emptyClaimPhotos);
    }

    [Fact]
    public async Task Should_RunProvidersConcurrently_BatchNamesOnce_AndPreserveSectionOrder()
    {
        Guid ownId = await MemberIdAsync(Alice);
        Guid other1 = Guid.NewGuid();
        Guid other2 = Guid.NewGuid();
        var tracker = new ConcurrencyTracker();
        var directory = new CountingMemberDirectory(new Dictionary<Guid, string>
        {
            [other1] = "Bri",
            [other2] = "Caz"
        });

        // Deliberately give earlier providers longer delays than later ones to verify registration order is preserved.
        TimeSpan[] delays =
        [
            TimeSpan.FromMilliseconds(140),
            TimeSpan.FromMilliseconds(120),
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(80),
            TimeSpan.FromMilliseconds(60),
            TimeSpan.FromMilliseconds(40)
        ];
        IMemberDataSource[] providers =
        [
            new DelayedDataSource("first", delays[0], [ownId, other1], tracker),
            new DelayedDataSource("second", delays[1], [other1], tracker),
            new DelayedDataSource("third", delays[2], [other2], tracker),
            new DelayedDataSource("fourth", delays[3], [other1, other2], tracker),
            new DelayedDataSource("fifth", delays[4], [], tracker),
            new DelayedDataSource("sixth", delays[5], [ownId], tracker)
        ];

        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
        var alerts = scope.ServiceProvider.GetRequiredService<AlertSender<MembersDbContext>>();
        var contact = scope.ServiceProvider.GetRequiredService<IOptions<SuspensionOptions>>();
        var exporter = new DataExporter(providers, directory, db, alerts, contact, Clock);

        var sw = Stopwatch.StartNew();
        PreparedExport export = await exporter.PrepareAsync(new ExportedMember(ownId, "alice"), CancellationToken.None);
        sw.Stop();

        double sequentialSumMs = delays.Sum(delay => delay.TotalMilliseconds);
        output.WriteLine($"Parallel providers: {sw.ElapsedMilliseconds} ms vs {sequentialSumMs} ms sequential, maxInFlight={tracker.MaxInFlight}");

        Assert.True(tracker.MaxInFlight >= 2, $"Expected providers to overlap concurrently, observed maxInFlight={tracker.MaxInFlight}.");
        Assert.True(sw.ElapsedMilliseconds < sequentialSumMs, $"Expected elapsed {sw.ElapsedMilliseconds}ms < sequential sum {sequentialSumMs}ms.");
        Assert.Equal(1, directory.FindNamesCalls);
        Assert.Equal(
            new[] { other1, other2 }.OrderBy(id => id).ToArray(),
            directory.LastRequestedIds.OrderBy(id => id).ToArray());

        // Verify exact provider registration order in the generated JSON.
        using var zipStream = new MemoryStream();
        await export.WriteAsync(zipStream, CancellationToken.None);
        zipStream.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry(DataExporter.JsonName)!.Open());
        JsonElement root = JsonDocument.Parse(await reader.ReadToEndAsync()).RootElement;
        Assert.Equal(
            ["formatVersion", "exportedAt", "first", "second", "third", "fourth", "fifth", "sixth"],
            root.EnumerateObject().Select(property => property.Name));
        Assert.Equal("You", root.GetProperty("first").GetProperty("members")[0].GetString());
        Assert.Equal("Bri", root.GetProperty("first").GetProperty("members")[1].GetString());
        Assert.Equal("Caz", root.GetProperty("third").GetProperty("members")[0].GetString());
    }

    [Fact]
    public async Task Should_SkipFindNamesAsync_When_NoOtherMembersReferenced()
    {
        Guid ownId = await MemberIdAsync(Alice);
        var directory = new CountingMemberDirectory(new Dictionary<Guid, string>());
        IMemberDataSource[] providers =
        [
            new DelayedDataSource("onlySelf", TimeSpan.Zero, [ownId], new ConcurrencyTracker()),
            new DelayedDataSource("empty", TimeSpan.Zero, [], new ConcurrencyTracker())
        ];

        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
        var alerts = scope.ServiceProvider.GetRequiredService<AlertSender<MembersDbContext>>();
        var contact = scope.ServiceProvider.GetRequiredService<IOptions<SuspensionOptions>>();
        var exporter = new DataExporter(providers, directory, db, alerts, contact, Clock);

        await exporter.PrepareAsync(new ExportedMember(ownId, "alice"), CancellationToken.None);

        Assert.Equal(0, directory.FindNamesCalls);
    }

    [Fact]
    public async Task Should_OverlapAccountDetailsHttpCall_With_MembersDbContextQueries()
    {
        Guid ownId = await MemberIdAsync(Alice);
        var releaseAccount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accountStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingAccounts = new BlockingAccountDetails(accountStarted, releaseAccount);

        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
        var vouches = scope.ServiceProvider.GetRequiredService<Vouches>();
        var membersData = new MembersData(db, blockingAccounts, vouches);

        _sql.Reset();
        Task<PendingExportSections> collectTask = membersData.CollectAsync(new ExportedMember(ownId, "alice"), CancellationToken.None);
        await accountStarted.Task;

        // Wait briefly for MembersDbContext queries to execute while GetAsync is still blocked.
        var deadline = Stopwatch.StartNew();
        while (_sql.Snapshot().Length < 6 && deadline.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(10);

        int queriesWhileAccountBlocked = _sql.Snapshot().Length;
        Assert.False(collectTask.IsCompleted);
        Assert.True(
            queriesWhileAccountBlocked >= 6,
            $"Expected all 6 MembersDbContext queries to run while IAccountDetails.GetAsync was still in flight, observed {queriesWhileAccountBlocked}.");

        releaseAccount.SetResult();
        PendingExportSections pending = await collectTask;
        Assert.Equal(7, pending.Build(new ExportedNames(ownId, new Dictionary<Guid, string>())).Count);
    }

    private static bool IsNameLookupQuery(string sql) =>
        sql.Contains("SELECT [m].[Id], [m].[DisplayName]", StringComparison.OrdinalIgnoreCase) &&
        sql.Contains("FROM [members].[Members]", StringComparison.OrdinalIgnoreCase);

    private async Task ArrangeRichMultiModuleDataAsync(Guid alice, Guid bob, Guid carol, Guid dan)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        await SetAreaAsync(Alice, "Cobh, Co. Cork");
        await WriteAsync(Alice, "See you & your van");
        await WriteAsync(Bob, "I will bring it back");
        await HandOverAsync();
        await ReturnAsync(Alice);
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(photos: [Photo()]));
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob, [Photo()]));
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, await WantedIdAsync()));
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Alice, "Bobby was kind"));
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Bob, "Ally was patient"));

        await WithAsync<CommerceDbContext, int>(db =>
        {
            var business = new Business
            {
                Id = Guid.NewGuid(), OwnerMemberId = alice, Name = "Ally Wholesale",
                ContactEmail = "ally-trade@example.ie", VatNumber = "IE1234567T",
                AddressLine1 = "1 Quay Road", Place = "Cobh, Co. Cork", IsComplete = true,
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            db.MemberRoles.Add(new MemberRole { MemberId = alice, Role = CommerceRole.Wholesaler, IsDefault = true, AddedAtUtc = now });
            db.Businesses.Add(business);
            db.BusinessChanges.Add(new BusinessChange
            {
                Id = Guid.NewGuid(), BusinessId = business.Id, ChangedByMemberId = alice,
                ChangedAtUtc = now, ChangedFields = "Created", Name = business.Name,
                ContactEmail = business.ContactEmail, VatNumber = business.VatNumber,
                AddressLine1 = business.AddressLine1, Place = business.Place, IsComplete = true
            });
            db.Affiliations.Add(new Affiliation
            {
                Id = Guid.NewGuid(), BusinessId = business.Id,
                WholesalerMemberId = alice, SalespersonMemberId = bob,
                Status = AffiliationStatus.Accepted, Note = "Munster retail",
                RequestedAtUtc = now, DecidedAtUtc = now
            });
            return db.SaveChangesAsync();
        });

        await WithAsync<MembersDbContext, int>(db =>
        {
            db.AddRange(
                new Vouch { AuthorId = alice, SubjectId = bob, CreatedAtUtc = now },
                new Vouch { AuthorId = bob, SubjectId = alice, CreatedAtUtc = now },
                new Block { BlockerId = alice, BlockedId = dan, CreatedAtUtc = now });
            return db.SaveChangesAsync();
        });

        await WithAsync<ModerationDbContext, int>(db =>
        {
            var sent = new ModerationCase
            {
                SubjectType = ReportSubject.Member, SubjectId = bob, MemberId = bob, Title = "", OpenedAtUtc = now
            };
            sent.Add(new Report
            {
                Id = Guid.NewGuid(), ReporterId = alice, Reason = ReportReason.Other, Details = "Report", ReportedAtUtc = now
            });
            sent.Close(CaseOutcome.Warned, "Staff note", "the-moderator", now);
            db.Add(sent);
            return db.SaveChangesAsync();
        });

        using HttpResponseMessage draft = await Alice.PostAsJsonAsync(CatalogueTests.Path, CatalogueTests.Draft("BENCH-01"));
        draft.EnsureSuccessStatusCode();
        using HttpResponseMessage delivery = await Alice.PutAsJsonAsync("/api/v1/catalogue/me/delivery",
            new { version = Guid.Empty, collection = true, fees = new Dictionary<string, decimal> { ["Donegal"] = 5m } });
        delivery.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Unused" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed class ConcurrencyTracker
    {
        private int _inFlight;
        private int _maxInFlight;

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public void Enter()
        {
            int current = Interlocked.Increment(ref _inFlight);
            int observed = Volatile.Read(ref _maxInFlight);
            while (current > observed && Interlocked.CompareExchange(ref _maxInFlight, current, observed) != observed)
                observed = Volatile.Read(ref _maxInFlight);
        }

        public void Exit() => Interlocked.Decrement(ref _inFlight);
    }

    private sealed class DelayedDataSource(
        string key, TimeSpan delay, Guid[] memberIds, ConcurrencyTracker tracker) : IMemberDataSource
    {
        public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
        {
            tracker.Enter();
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken);
                return new PendingExportSections(memberIds, names =>
                [
                    new ExportSection(key, key, new { Members = memberIds.Select(id => names[id]).ToArray() })
                ]);
            }
            finally
            {
                tracker.Exit();
            }
        }
    }

    private sealed class CountingMemberDirectory(IReadOnlyDictionary<Guid, string> knownNames) : IMemberDirectory
    {
        private int _findNamesCalls;

        public int FindNamesCalls => Volatile.Read(ref _findNamesCalls);
        public Guid[] LastRequestedIds { get; private set; } = [];

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Dictionary<Guid, string>> FindNamesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _findNamesCalls);
            LastRequestedIds = [.. ids];
            return Task.FromResult(ids
                .Where(knownNames.ContainsKey)
                .ToDictionary(id => id, id => knownNames[id]));
        }

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class BlockingAccountDetails(
        TaskCompletionSource started, TaskCompletionSource release) : IAccountDetails
    {
        public async Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return new AccountDetails("Ally O'Neill", "ally@example.com", null, false, []);
        }
    }

    private sealed class InterceptorConfiguration<TContext>(IInterceptor interceptor)
        : IDbContextOptionsConfiguration<TContext> where TContext : DbContext
    {
        public void Configure(IServiceProvider serviceProvider, DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.AddInterceptors(interceptor);
    }

    private sealed class SqlRecordingInterceptor : DbCommandInterceptor
    {
        private ConcurrentQueue<string> _commands = new();

        public void Reset() => _commands = new ConcurrentQueue<string>();

        public string[] Snapshot() => [.. _commands];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            _commands.Enqueue(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            _commands.Enqueue(command.CommandText);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
