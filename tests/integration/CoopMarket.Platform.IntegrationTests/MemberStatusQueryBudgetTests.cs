using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using CoopMarket.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Verifies per-request MembersDbContext query budgets and combined account status semantics.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MemberStatusQueryBudgetTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMilliseconds(1)
    };

    private readonly ITestOutputHelper _output;
    private readonly MembersQueryProbe _probe = new();
    private readonly MembersQueryProbe _commerce = new();
    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public MemberStatusQueryBudgetTests(SqlServerFixture sqlServer, ITestOutputHelper output)
    {
        _output = output;
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(_clock);
                services.ConfigureDbContext<CommerceDbContext>(options => options.AddInterceptors(_commerce));
                services.ConfigureDbContext<MembersDbContext>(options => options.AddInterceptors(_probe));
            });
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new MembersDbContext(
            new DbContextOptionsBuilder<MembersDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_ReadRolesOnceOnlyOnCommerceEndpoints_When_TheWebClientSendsAnActiveRole()
    {
        using HttpClient client = await SignInAsync("trader", "Trader");
        using var assigned = await client.PutAsJsonAsync("/api/v1/commerce/me/roles",
            new { roles = new[] { "Wholesaler" }, defaultRole = "Wholesaler" });
        assigned.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add("X-Active-Role", "Wholesaler");

        foreach (string route in new[] { "me", "alerts/unseen", "commerce/me", "commerce/me/business/changes" })
        {
            _probe.Reset();
            _commerce.Reset();
            using var response = await client.GetAsync("/api/v1/" + route);
            response.EnsureSuccessStatusCode();
            int roleReads = _commerce.Commands.Count(sql => sql.Contains("[MemberRoles]", StringComparison.Ordinal));
            _output.WriteLine($"{route} member reads: {_probe.Commands.Count}, role reads: {roleReads}");
            Assert.Equal(route.StartsWith("commerce/", StringComparison.Ordinal) ? 1 : 0, roleReads);
            Assert.InRange(_probe.Commands.Count, 0, 1);
        }
    }

    [Fact]
    public async Task Should_ExecuteAtMostOneMembersQueryPerRequest_AcrossActiveRoleWritesStandardWritesAndActiveRoleReads()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");
        using HttpResponseMessage areaResponse = await alice.PutAsJsonAsync("/api/v1/members/me/area", new { place = "Cork" });
        Assert.Equal(HttpStatusCode.OK, areaResponse.StatusCode);

        using HttpResponseMessage assignRoles = await alice.PutAsJsonAsync(
            "/api/v1/commerce/me/roles",
            new { roles = new[] { "Wholesaler", "Customer" }, defaultRole = "Wholesaler" });
        Assert.Equal(HttpStatusCode.OK, assignRoles.StatusCode);

        // 1. Active-role write: SuspensionGate + CommerceRoleGate + SaveBusinessAsync handler (4 -> 1).
        _probe.Reset();
        using (var activeRoleWrite = new HttpRequestMessage(HttpMethod.Put, "/api/v1/commerce/me/business")
               {
                   Content = JsonContent.Create(new { name = "Harbour Trade", isNotVatRegistered = true })
               })
        {
            activeRoleWrite.Headers.Add("X-Active-Role", "Wholesaler");
            using HttpResponseMessage response = await alice.SendAsync(activeRoleWrite);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        int activeRoleWriteQueries = _probe.Commands.Count;
        _output.WriteLine($"Active-role write MembersDbContext queries: {activeRoleWriteQueries}");

        // 2. Standard write (no X-Active-Role): SuspensionGate + SaveRolesAsync handler (3 -> 1).
        _probe.Reset();
        using (HttpResponseMessage response = await alice.PutAsJsonAsync(
                   "/api/v1/commerce/me/roles",
                   new { roles = new[] { "Wholesaler", "Customer" }, defaultRole = "Customer" }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        int standardWriteQueries = _probe.Commands.Count;
        _output.WriteLine($"Standard write MembersDbContext queries: {standardWriteQueries}");

        // 3. Active-role read: CommerceRoleGate + GetOwnAsync handler (2 -> 1).
        _probe.Reset();
        using (var activeRoleRead = new HttpRequestMessage(HttpMethod.Get, "/api/v1/commerce/me"))
        {
            activeRoleRead.Headers.Add("X-Active-Role", "Wholesaler");
            using HttpResponseMessage response = await alice.SendAsync(activeRoleRead);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        int activeRoleReadQueries = _probe.Commands.Count;
        _output.WriteLine($"Active-role read MembersDbContext queries: {activeRoleReadQueries}");

        // 4. Null result memoization: account without profile on active-role write (SuspensionGate + CommerceRoleGate).
        using HttpClient stranger = CreateClientFor("stranger-no-profile");
        _probe.Reset();
        using (var strangerWrite = new HttpRequestMessage(HttpMethod.Put, "/api/v1/commerce/me/business")
               {
                   Content = JsonContent.Create(new { name = "Ghost", isNotVatRegistered = true })
               })
        {
            strangerWrite.Headers.Add("X-Active-Role", "Wholesaler");
            using HttpResponseMessage response = await stranger.SendAsync(strangerWrite);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        int strangerWriteQueries = _probe.Commands.Count;
        _output.WriteLine($"No-profile active-role write MembersDbContext queries: {strangerWriteQueries}");

        Assert.Equal(1, activeRoleWriteQueries);
        Assert.Equal(1, standardWriteQueries);
        Assert.Equal(1, activeRoleReadQueries);
        Assert.Equal(1, strangerWriteQueries);
    }

    [Fact]
    public async Task Should_BlockDeletedAccountWithRetainedDepartureRow_InOneMembersQuery()
    {
        const string deletedAccount = "deleted-account";
        using (HttpClient _ = await SignInAsync("seed-user", "Seeder"))
        {
            // Ensures database and migrations are initialized before seeding Departure directly.
        }

        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            MembersDbContext db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
            db.Departures.Add(new Departure
            {
                AccountId = deletedAccount,
                MemberId = Guid.NewGuid(),
                StartedAtUtc = _clock.GetUtcNow().AddHours(-2),
                ConfirmedAtUtc = _clock.GetUtcNow().AddHours(-2),
                FinishedAtUtc = _clock.GetUtcNow().AddHours(-1)
            });
            await db.SaveChangesAsync();
        }

        using HttpClient ghost = CreateClientFor(deletedAccount);

        _probe.Reset();
        using HttpResponseMessage recreate = await ghost.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Returned" });
        Assert.Equal(HttpStatusCode.Forbidden, recreate.StatusCode);
        Assert.Single(_probe.Commands);

        _probe.Reset();
        using HttpResponseMessage roles = await ghost.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer" } });
        Assert.Equal(HttpStatusCode.Forbidden, roles.StatusCode);
        Assert.Single(_probe.Commands);
    }

    [Fact]
    public async Task Should_PreserveDepartureAndPresentSemantics_And_InvalidateCacheAfterWrites()
    {
        using HttpClient unconfirmedClient = await SignInAsync("unconfirmed-leaving", "Unconfirmed");
        using HttpClient confirmedClient = await SignInAsync("confirmed-leaving", "Confirmed");
        using HttpClient mutableClient = await SignInAsync("mutable-member", "Mutable");

        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            MembersDbContext db = scope.ServiceProvider.GetRequiredService<MembersDbContext>();
            Member unconfirmedMember = await db.Members.SingleAsync(m => m.AccountId == "unconfirmed-leaving");
            Member confirmedMember = await db.Members.SingleAsync(m => m.AccountId == "confirmed-leaving");

            db.Departures.Add(new Departure
            {
                AccountId = unconfirmedMember.AccountId,
                MemberId = unconfirmedMember.Id,
                StartedAtUtc = _clock.GetUtcNow()
            });
            db.Departures.Add(new Departure
            {
                AccountId = confirmedMember.AccountId,
                MemberId = confirmedMember.Id,
                StartedAtUtc = _clock.GetUtcNow(),
                ConfirmedAtUtc = _clock.GetUtcNow()
            });
            await db.SaveChangesAsync();
        }

        // Unconfirmed departure blocks writes via SuspensionGate, yet Present() still returns MemberSummary.
        _probe.Reset();
        using HttpResponseMessage unconfirmedWrite = await unconfirmedClient.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles = new[] { "Customer" } });
        Assert.Equal(HttpStatusCode.Forbidden, unconfirmedWrite.StatusCode);
        Assert.Single(_probe.Commands);

        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            MemberProfiles profiles = scope.ServiceProvider.GetRequiredService<MemberProfiles>();
            IMemberDirectory directory = scope.ServiceProvider.GetRequiredService<IMemberDirectory>();

            _probe.Reset();
            Assert.True(await profiles.IsLeavingAsync("unconfirmed-leaving", CancellationToken.None));
            MemberSummary? unconfirmedSummary = await directory.FindByAccountAsync("unconfirmed-leaving", CancellationToken.None);
            Assert.NotNull(unconfirmedSummary);
            Assert.Equal("Unconfirmed", unconfirmedSummary.DisplayName);
            Assert.Single(_probe.Commands);

            _probe.Reset();
            Assert.True(await profiles.IsLeavingAsync("confirmed-leaving", CancellationToken.None));
            MemberSummary? confirmedSummary = await directory.FindByAccountAsync("confirmed-leaving", CancellationToken.None);
            Assert.Null(confirmedSummary);
            Assert.Single(_probe.Commands);
        }

        // Cache invalidation after GetOrCreateAsync, SetAreaAsync, and TakeAreaPromptAsync in the same scope.
        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            MemberProfiles profiles = scope.ServiceProvider.GetRequiredService<MemberProfiles>();
            IMemberDirectory directory = scope.ServiceProvider.GetRequiredService<IMemberDirectory>();
            PlaceDirectory places = scope.ServiceProvider.GetRequiredService<PlaceDirectory>();
            Area cork = places.Find("Cork")!;

            // 1. Prime null cache, then GetOrCreateAsync invalidates it.
            Assert.Null(await directory.FindByAccountAsync("brand-new", CancellationToken.None));
            Member created = await profiles.GetOrCreateAsync("brand-new", "Brand New", CancellationToken.None);
            MemberSummary? afterCreate = await directory.FindByAccountAsync("brand-new", CancellationToken.None);
            Assert.NotNull(afterCreate);
            Assert.Equal(created.Id, afterCreate.Id);
            Assert.Null(afterCreate.Area);

            // 2. TakeAreaPromptAsync invalidates cache on update.
            _probe.Reset();
            Assert.True(await profiles.TakeAreaPromptAsync("brand-new", CancellationToken.None));
            MemberSummary? afterPrompt = await directory.FindByAccountAsync("brand-new", CancellationToken.None);
            Assert.NotNull(afterPrompt);
            Assert.Single(_probe.Commands);

            // 3. SetAreaAsync invalidates cache so subsequent lookup reflects the new Area.
            Assert.NotNull(await profiles.SetAreaAsync("brand-new", cork, CancellationToken.None));
            MemberSummary? afterArea = await directory.FindByAccountAsync("brand-new", CancellationToken.None);
            Assert.NotNull(afterArea);
            Assert.Equal(cork, afterArea.Area);
        }

        // Sanity check that mutableClient still works cleanly.
        using HttpResponseMessage ok = await mutableClient.PutAsJsonAsync("/api/v1/members/me/area", new { place = "Cork" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    private HttpClient CreateClientFor(string accountId)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{accountId}|api");
        return client;
    }

    private async Task<HttpClient> SignInAsync(string accountId, string displayName)
    {
        HttpClient client = CreateClientFor(accountId);
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private sealed class MembersQueryProbe : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _commands = new();

        public IReadOnlyCollection<string> Commands => [.. _commands];

        public void Reset()
        {
            while (_commands.TryDequeue(out _)) { }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            _commands.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }
    }
}
