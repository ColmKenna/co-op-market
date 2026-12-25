using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using CoopMarket.Modules;
using CoopMarket.Web;
using CoopMarket.Web.Sessions;
using CoopMarket.Web.Sessions.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class WebsiteSessionTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly WebsiteSite _site;
    private readonly ITestOutputHelper _output;

    public WebsiteSessionTests(SqlServerFixture sqlServer, ITestOutputHelper output)
    {
        _output = output;
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _site = new WebsiteSite(_connectionString);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _site.DisposeAsync();
        await using SessionsDbContext db = CreateContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_KeepTheCookieOnlyForMembersWhoAskedForIt(bool rememberMe)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1", rememberMe);

        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(rememberMe, browser.CookieExpires is not null);
        if (rememberMe)
            Assert.Equal(_site.Clock.GetUtcNow().AddDays(30), browser.CookieExpires!.Value, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Should_SignOutEverywhere_When_TheAccountIsDeleted()
    {
        using WebsiteBrowser browser = _site.OpenBrowser(), phone = _site.OpenBrowser(), other = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");
        await phone.SignInAsync("alice", "s2", rememberMe: true);
        await other.SignInAsync("bob", "s3");

        // Nothing happens unless the API agrees.
        Assert.Equal("/", (await browser.SendFormAsync("/Account/Delete"))?.ToString());
        Assert.True(await browser.IsSignedInAsync());

        _site.ApiStatus = HttpStatusCode.Accepted;
        Uri? next = await browser.SendFormAsync("/Account/Delete");

        Assert.StartsWith("https://localhost:7201/connect/endsession", next?.ToString());
        _site.ApiStatus = HttpStatusCode.ServiceUnavailable;
        Assert.False(await browser.IsSignedInAsync());
        Assert.False(await phone.IsSignedInAsync());
        Assert.True(await other.IsSignedInAsync());
    }

    [Theory]
    [InlineData("/Account/Delete")]
    [InlineData("/Account/Download")]
    public async Task Should_AskForThePasswordAgain_BeforeAnAccountIsDeletedOrItsDataDownloaded(string page)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");

        Uri? next = await browser.SendFormAsync(page + "?handler=SignIn");

        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(next!.Query);
        Assert.Equal("login", query["prompt"]);
        Assert.Equal(page, query["return_page"]);
    }

    [Theory]
    [InlineData(29, true)]
    [InlineData(31, false)]
    public async Task Should_CountThirtyDaysFromTheLastVisit(int idleDays, bool isSignedIn)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1", rememberMe: true);

        _site.Clock.Advance(TimeSpan.FromDays(10));
        Assert.True(await browser.IsSignedInAsync());
        _site.Clock.Advance(TimeSpan.FromDays(idleDays));

        Assert.Equal(isSignedIn, await browser.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_EndEarlierSessionsOnly_When_TheAccountsAccessIsRevoked()
    {
        using WebsiteBrowser laptop = _site.OpenBrowser();
        using WebsiteBrowser phone = _site.OpenBrowser();
        using WebsiteBrowser bob = _site.OpenBrowser();
        await laptop.SignInAsync("alice", "s1");
        await phone.SignInAsync("alice", "s2");
        await bob.SignInAsync("bob", "s3");
        string notice = _site.SignInServer.CreateNotice("alice");

        Assert.Equal(HttpStatusCode.OK, await _site.NotifyAsync(notice));

        Assert.False(await laptop.IsSignedInAsync());
        Assert.False(await phone.IsSignedInAsync());
        Assert.True(await bob.IsSignedInAsync());

        // Times in tokens are whole seconds.
        await Task.Delay(TimeSpan.FromSeconds(1.1));
        await laptop.SignInAsync("alice", "s4");
        Assert.Equal(HttpStatusCode.OK, await _site.NotifyAsync(notice)); // sent again
        Assert.True(await laptop.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_EndOneSession_When_TheNoticeNamesIt()
    {
        using WebsiteBrowser laptop = _site.OpenBrowser();
        using WebsiteBrowser phone = _site.OpenBrowser();
        await laptop.SignInAsync("alice", "s1");
        await phone.SignInAsync("alice", "S1"); // IDs are case-sensitive

        string notice = _site.SignInServer.CreateNotice("alice", "s1");
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _site.NotifyAsync(notice)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer));
        Assert.False(await laptop.IsSignedInAsync());
        Assert.True(await phone.IsSignedInAsync());
    }

    public static TheoryData<string> FalseNotices =>
        ["forged", "issuer", "audience", "type", "event", "nonce", "expired", "nobody", "garbage"];

    [Theory]
    [MemberData(nameof(FalseNotices))]
    public async Task Should_IgnoreTheNotice_When_ItIsNotFromTheSignInServer(string fault)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");
        SignInServer server = _site.SignInServer;

        HttpStatusCode answer = await _site.NotifyAsync(fault switch
        {
            "forged" => server.CreateNotice(isForged: true),
            "issuer" => server.CreateNotice(issuer: "https://evil.example"),
            "audience" => server.CreateNotice(audience: "another-application"),
            "type" => server.CreateNotice(type: "JWT"),
            "event" => server.CreateNotice(logoutEvent: "something-else"),
            "nonce" => server.CreateNotice(hasNonce: true),
            "expired" => server.CreateNotice(age: TimeSpan.FromHours(1)),
            "nobody" => server.CreateNotice(account: null),
            _ => "garbage"
        });

        Assert.Equal(HttpStatusCode.BadRequest, answer);
        Assert.True(await browser.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_RefuseACopiedCookie_When_TheMemberSignedOut()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1", rememberMe: true);
        WebsiteBrowser copy = browser.Copy();
        Assert.True(await copy.IsSignedInAsync());

        Uri? next = await browser.SignOutAsync();

        Assert.StartsWith("https://localhost:7201/connect/endsession", next?.ToString());
        Assert.False(await browser.IsSignedInAsync());
        Assert.False(await copy.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_AskForThePassword_When_TheSignInServerStillHasAnEndedSession()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");
        await browser.SignOutAsync(); // but the sign-in server never hears of it

        Uri? next = await browser.TrySignInAsync("alice", "s1", passwordAge: TimeSpan.FromMinutes(1));

        Assert.StartsWith("https://localhost:7201/connect/authorize", next?.ToString());
        Assert.Contains("prompt=login", next!.Query);
        Assert.False(await browser.IsSignedInAsync());

        // The server keeps the session's ID after the password. Times in tokens are whole seconds.
        await Task.Delay(TimeSpan.FromSeconds(1.1));
        await browser.SignInAsync("alice", "s1");
        Assert.True(await browser.IsSignedInAsync());
    }

    [Theory]
    [InlineData(RenewalAnswer.Accept, true)]
    [InlineData(RenewalAnswer.Unreachable, true)]
    [InlineData(RenewalAnswer.Refuse, false)]
    public async Task Should_EndTheSessionOnlyWhenRenewalIsRefused(RenewalAnswer answer, bool isSignedIn)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");
        WebsiteBrowser copy = browser.Copy();
        _site.SignInServer.Renewal = answer;

        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(0, _site.SignInServer.Renewals);
        _site.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(isSignedIn, await browser.IsSignedInAsync());
        Assert.NotEqual(0, _site.SignInServer.Renewals);
        _site.SignInServer.Renewal = RenewalAnswer.Accept;
        Assert.Equal(isSignedIn, await copy.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_ForgetEndedSessions_When_NoCookieCanBeLeft()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");
        await browser.SignOutAsync();

        _site.Clock.Advance(TimeSpan.FromDays(30));
        await browser.SignInAsync("alice", "s2");
        await browser.SignOutAsync();
        await using SessionsDbContext db = CreateContext();
        Assert.Equal(2, await db.EndedSessions.CountAsync());

        _site.Clock.Advance(TimeSpan.FromDays(2));
        await browser.SignInAsync("alice", "s3");
        await browser.SignOutAsync();

        // Advance past the periodic cleanup interval so the background service purges expired rows.
        _site.Clock.Advance(EndedSessionsCleanupService.Interval);
        await WaitUntilAsync(async () =>
            (await db.EndedSessions.Select(ended => ended.Key).Order().ToListAsync())
            .SequenceEqual(["session:s2", "session:s3"]));

        Assert.Equal(["session:s2", "session:s3"],
            await db.EndedSessions.Select(ended => ended.Key).Order().ToListAsync());
    }

    [Fact]
    public async Task Should_DeleteExpiredEndedSessionsInBoundedBatches_When_CleanupRuns()
    {
        // Ensure the database is created and migrated via the test host.
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "seed");

        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        DateTimeOffset start = clock.GetUtcNow();
        await using SessionsDbContext db = CreateContext();
        var endedSessions = new EndedSessions(db, _site.Services.GetRequiredService<IMemoryCache>(), clock);

        await endedSessions.EndAsync("e1", start.AddMinutes(1), CancellationToken.None);
        await endedSessions.EndAsync("e2", start.AddMinutes(2), CancellationToken.None);
        await endedSessions.EndAsync("e3", start.AddMinutes(3), CancellationToken.None);
        await endedSessions.EndAsync("e4", start.AddMinutes(4), CancellationToken.None);
        await endedSessions.EndAsync("e5", start.AddMinutes(5), CancellationToken.None);

        clock.Advance(TimeSpan.FromDays(32));
        await endedSessions.EndAsync("active", clock.GetUtcNow(), CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => endedSessions.CleanupExpiredAsync(batchSize: 0));

        Assert.Equal(2, await endedSessions.CleanupExpiredAsync(batchSize: 2));
        Assert.Equal(["session:active", "session:e3", "session:e4", "session:e5"],
            await db.EndedSessions.Select(ended => ended.Key).Order().ToListAsync());

        Assert.Equal(2, await endedSessions.CleanupExpiredAsync(batchSize: 2));
        Assert.Equal(["session:active", "session:e5"],
            await db.EndedSessions.Select(ended => ended.Key).Order().ToListAsync());

        Assert.Equal(1, await endedSessions.CleanupExpiredAsync(batchSize: 2));
        Assert.Equal(["session:active"],
            await db.EndedSessions.Select(ended => ended.Key).Order().ToListAsync());

        Assert.Equal(0, await endedSessions.CleanupExpiredAsync(batchSize: 2));
    }

    [Fact]
    public async Task Should_KeepLatestEndedAtUtc_When_ReplayingOutOfOrderNotices()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "seed");

        DateTimeOffset t1 = _site.Clock.GetUtcNow();
        DateTimeOffset t2 = t1.AddMinutes(5);
        DateTimeOffset t3 = t1.AddMinutes(10);

        await using (AsyncServiceScope scope = _site.Services.CreateAsyncScope())
        {
            EndedSessions endedSessions = scope.ServiceProvider.GetRequiredService<EndedSessions>();
            await endedSessions.EndAsync("s1", t2, CancellationToken.None);
            await endedSessions.EndAsync("s1", t1, CancellationToken.None);
            await endedSessions.EndAllAsync("alice", t2, CancellationToken.None);
            await endedSessions.EndAllAsync("alice", t1, CancellationToken.None);
        }

        await using (SessionsDbContext db = CreateContext())
        {
            EndedSession sessionRow = await db.EndedSessions.SingleAsync(ended => ended.Key == "session:s1");
            EndedSession accountRow = await db.EndedSessions.SingleAsync(ended => ended.Key == "account:alice");
            Assert.Equal(t2, sessionRow.EndedAtUtc);
            Assert.Equal(t2, accountRow.EndedAtUtc);
        }

        await using (AsyncServiceScope scope = _site.Services.CreateAsyncScope())
        {
            EndedSessions endedSessions = scope.ServiceProvider.GetRequiredService<EndedSessions>();
            await endedSessions.EndAsync("s1", t3, CancellationToken.None);
            await endedSessions.EndAllAsync("alice", t3, CancellationToken.None);
        }

        await using (SessionsDbContext db = CreateContext())
        {
            EndedSession sessionRow = await db.EndedSessions.SingleAsync(ended => ended.Key == "session:s1");
            EndedSession accountRow = await db.EndedSessions.SingleAsync(ended => ended.Key == "account:alice");
            Assert.Equal(t3, sessionRow.EndedAtUtc);
            Assert.Equal(t3, accountRow.EndedAtUtc);
        }
    }

    [Fact]
    public async Task Should_HandleConcurrentBackChannelBursts_WithoutDuplicateKeyErrors()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "seed");

        DateTimeOffset baseTime = _site.Clock.GetUtcNow();
        DateTimeOffset[] lowerTimestamps = Enumerable.Range(0, 20)
            .Select(offset => baseTime.AddSeconds(offset))
            .ToArray();
        DateTimeOffset[] upperTimestamps = Enumerable.Range(0, 10)
            .Select(offset => baseTime.AddSeconds(100 + offset))
            .ToArray();

        Task[] tasks = lowerTimestamps
            .Select(timestamp => RunInScopeAsync(ended => ended.EndAsync("burst", timestamp, CancellationToken.None)))
            .Concat(upperTimestamps
                .Select(timestamp => RunInScopeAsync(ended => ended.EndAsync("BURST", timestamp, CancellationToken.None))))
            .ToArray();

        await Task.WhenAll(tasks);

        await using SessionsDbContext db = CreateContext();
        EndedSession lowerRow = await db.EndedSessions.AsNoTracking().SingleAsync(ended => ended.Key == "session:burst");
        EndedSession upperRow = await db.EndedSessions.AsNoTracking().SingleAsync(ended => ended.Key == "session:BURST");
        Assert.Equal(lowerTimestamps.Max(), lowerRow.EndedAtUtc);
        Assert.Equal(upperTimestamps.Max(), upperRow.EndedAtUtc);
    }

    [Fact]
    public async Task Should_ExecuteSingleSqlCommandPerWrite_WithoutInlineDelete()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "seed");

        DateTimeOffset baseTime = _site.Clock.GetUtcNow();
        var counter = new CommandCountInterceptor();
        await using SessionsDbContext db = CreateContext(counter);
        var endedSessions = new EndedSessions(db, _site.Services.GetRequiredService<IMemoryCache>(), _site.Clock);

        // Seed an expired row directly so we can verify writes do not delete it inline.
        db.EndedSessions.Add(new EndedSession
        {
            Key = "session:already-expired",
            EndedAtUtc = baseTime - EndedSessions.SessionLifetime - TimeSpan.FromDays(5)
        });
        await db.SaveChangesAsync();

        counter.Reset();
        await endedSessions.EndAsync("single-query", baseTime.AddMinutes(5), CancellationToken.None);
        Assert.Equal(1, counter.Count);

        counter.Reset();
        await endedSessions.EndAsync("single-query", baseTime.AddMinutes(1), CancellationToken.None);
        Assert.Equal(1, counter.Count);

        counter.Reset();
        await endedSessions.EndAsync("single-query", baseTime.AddMinutes(10), CancellationToken.None);
        Assert.Equal(1, counter.Count);

        counter.Reset();
        await endedSessions.EndAllAsync("alice", baseTime.AddMinutes(10), CancellationToken.None);
        Assert.Equal(1, counter.Count);

        Assert.True(await db.EndedSessions.AnyAsync(ended => ended.Key == "session:already-expired"));
    }

    [Fact]
    public async Task Should_RefuseToStartUntilMigrated_When_NotInDevelopment()
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory =
            new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("AllowedHosts", "localhost");
                builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("'website' migration bundle", error.Message);
    }

    [Fact]
    public void Should_HaveAMigrationForEveryModelChange()
    {
        using SessionsDbContext db = CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Should_AvoidDatabaseReads_When_SessionIsCachedInSteadyState()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");

        // Expire the cache populated during sign-in so we observe the warm-up read explicitly.
        _site.Clock.Advance(EndedSessions.CacheDuration + TimeSpan.FromSeconds(1));
        _site.ResetSessionsReadCount();

        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(1, _site.SessionsReadCount);

        _site.ResetSessionsReadCount();
        const int requestCount = 50;
        var latenciesMs = new double[requestCount];
        var stopwatch = new Stopwatch();
        for (int i = 0; i < requestCount; i++)
        {
            stopwatch.Restart();
            Assert.True(await browser.IsSignedInAsync());
            stopwatch.Stop();
            latenciesMs[i] = stopwatch.Elapsed.TotalMilliseconds;
        }

        Assert.Equal(0, _site.SessionsReadCount);

        Array.Sort(latenciesMs);
        double averageMs = latenciesMs.Average();
        double medianMs = (latenciesMs[(requestCount / 2) - 1] + latenciesMs[requestCount / 2]) / 2.0;
        _output.WriteLine(
            $"Steady-state ({requestCount} requests): SQL reads = {_site.SessionsReadCount}, " +
            $"avg = {averageMs:F3} ms, median = {medianMs:F3} ms");
    }

    [Fact]
    public async Task Should_RejectCachedSessionImmediately_When_RevokedViaSignOutBackChannelOrRenewal()
    {
        // 1. Local sign-out (LogoutModel -> EndAsync)
        using WebsiteBrowser signOutBrowser = _site.OpenBrowser();
        await signOutBrowser.SignInAsync("alice", "s1", rememberMe: true);
        WebsiteBrowser signOutCopy = signOutBrowser.Copy();
        Assert.True(await signOutCopy.IsSignedInAsync());
        _site.ResetSessionsReadCount();
        Assert.True(await signOutCopy.IsSignedInAsync());
        Assert.Equal(0, _site.SessionsReadCount);

        await signOutBrowser.SignOutAsync();
        Assert.False(await signOutCopy.IsSignedInAsync());

        // 2. Back-channel single-session logout (BackChannelLogoutEndpoint -> EndAsync)
        using WebsiteBrowser sessionBrowser = _site.OpenBrowser();
        await sessionBrowser.SignInAsync("alice", "s2");
        Assert.True(await sessionBrowser.IsSignedInAsync());
        _site.ResetSessionsReadCount();
        Assert.True(await sessionBrowser.IsSignedInAsync());
        Assert.Equal(0, _site.SessionsReadCount);

        Assert.Equal(HttpStatusCode.OK, await _site.NotifyAsync(_site.SignInServer.CreateNotice("alice", "s2")));
        Assert.False(await sessionBrowser.IsSignedInAsync());

        // 3. Back-channel account-wide logout (BackChannelLogoutEndpoint -> EndAllAsync)
        using WebsiteBrowser accountBrowser = _site.OpenBrowser();
        await accountBrowser.SignInAsync("bob", "s3");
        Assert.True(await accountBrowser.IsSignedInAsync());
        _site.ResetSessionsReadCount();
        Assert.True(await accountBrowser.IsSignedInAsync());
        Assert.Equal(0, _site.SessionsReadCount);

        Assert.Equal(HttpStatusCode.OK, await _site.NotifyAsync(_site.SignInServer.CreateNotice("bob")));
        Assert.False(await accountBrowser.IsSignedInAsync());

        // 4. Refused token renewal (UseSessionRenewal -> EndAsync)
        using WebsiteBrowser renewalBrowser = _site.OpenBrowser();
        await renewalBrowser.SignInAsync("carol", "s4");
        WebsiteBrowser renewalCopy = renewalBrowser.Copy();
        _site.SignInServer.Renewal = RenewalAnswer.Refuse;
        _site.Clock.Advance(TimeSpan.FromHours(1));

        // OnValidatePrincipal caches session:s4 at T+1h, then UseSessionRenewal revokes and evicts it.
        Assert.False(await renewalBrowser.IsSignedInAsync());
        _site.SignInServer.Renewal = RenewalAnswer.Accept;
        Assert.False(await renewalCopy.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_QueryDatabaseAgain_When_CacheTtlExpires()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");
        Assert.True(await browser.IsSignedInAsync());

        _site.ResetSessionsReadCount();
        _site.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(0, _site.SessionsReadCount);

        _site.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(1, _site.SessionsReadCount);

        _site.ResetSessionsReadCount();
        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(0, _site.SessionsReadCount);
    }

    [Fact]
    public async Task Should_IsolateCaseSensitiveSessionIdsInCache()
    {
        using WebsiteBrowser lower = _site.OpenBrowser();
        using WebsiteBrowser upper = _site.OpenBrowser();
        await lower.SignInAsync("alice", "s1");
        await upper.SignInAsync("alice", "S1");

        Assert.True(await lower.IsSignedInAsync());
        Assert.True(await upper.IsSignedInAsync());

        Assert.Equal(HttpStatusCode.OK, await _site.NotifyAsync(_site.SignInServer.CreateNotice("alice", "s1")));

        _site.ResetSessionsReadCount();
        Assert.True(await upper.IsSignedInAsync());
        Assert.Equal(0, _site.SessionsReadCount);

        Assert.False(await lower.IsSignedInAsync());
        Assert.Equal(1, _site.SessionsReadCount);
    }

    [Fact]
    public async Task Should_RejectMissingClaimsWithoutTouchingCacheOrDatabase()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");

        using IServiceScope scope = _site.Services.CreateScope();
        var endedSessions = scope.ServiceProvider.GetRequiredService<EndedSessions>();
        string authTime = _site.Clock.GetUtcNow().ToUnixTimeSeconds().ToString();

        _site.ResetSessionsReadCount();
        Assert.True(await endedSessions.HasEndedAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new("sub", "alice"), new("auth_time", authTime)])),
            CancellationToken.None));
        Assert.True(await endedSessions.HasEndedAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new("sid", "s1"), new("auth_time", authTime)])),
            CancellationToken.None));
        Assert.True(await endedSessions.HasEndedAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new("sid", "s1"), new("sub", "alice")])),
            CancellationToken.None));
        Assert.Equal(0, _site.SessionsReadCount);
    }

    [Fact]
    public async Task Should_QueryOnlyAccountKey_When_SessionIsCachedAndAccountIsMissing()
    {
        var readRecorder = new EndedSessionsReadRecorder();
        await using SessionsDbContext db = CreateContext(readRecorder);
        await db.Database.MigrateAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var endedSessions = new EndedSessions(db, cache, _site.Clock);
        DateTimeOffset signedInAt = _site.Clock.GetUtcNow();
        ClaimsPrincipal user = CreatePrincipal("alice", "s1", signedInAt);

        // Populate both session:s1 and account:alice in the cache.
        Assert.False(await endedSessions.HasEndedAsync(user, CancellationToken.None));

        // Evict only the account key so the next lookup hits (hasSession, !hasAccount).
        cache.Remove("EndedSession:account:alice");
        readRecorder.Reset();

        Assert.False(await endedSessions.HasEndedAsync(user, CancellationToken.None));
        Assert.Equal([["account:alice"]], readRecorder.QueriedKeys);

        // Both keys are now cached again.
        readRecorder.Reset();
        Assert.False(await endedSessions.HasEndedAsync(user, CancellationToken.None));
        Assert.Empty(readRecorder.QueriedKeys);

        // Revoking the account evicts only account:alice; session:s1 stays cached.
        await endedSessions.EndAllAsync("alice", signedInAt.AddSeconds(1), CancellationToken.None);
        readRecorder.Reset();

        Assert.True(await endedSessions.HasEndedAsync(user, CancellationToken.None));
        Assert.Equal([["account:alice"]], readRecorder.QueriedKeys);

        // Subsequent check short-circuits from cache without querying SQL Server.
        readRecorder.Reset();
        Assert.True(await endedSessions.HasEndedAsync(user, CancellationToken.None));
        Assert.Empty(readRecorder.QueriedKeys);
    }

    [Fact]
    public async Task Should_QueryOnlySessionKey_When_AccountIsCachedAndSessionIsMissing()
    {
        var readRecorder = new EndedSessionsReadRecorder();
        await using SessionsDbContext db = CreateContext(readRecorder);
        await db.Database.MigrateAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var endedSessions = new EndedSessions(db, cache, _site.Clock);
        DateTimeOffset signedInAt = _site.Clock.GetUtcNow();
        ClaimsPrincipal firstSession = CreatePrincipal("alice", "s1", signedInAt);
        ClaimsPrincipal secondSession = CreatePrincipal("alice", "s2", signedInAt);

        // Populate account:alice via s1, leaving session:s2 uncached.
        Assert.False(await endedSessions.HasEndedAsync(firstSession, CancellationToken.None));
        readRecorder.Reset();

        // Lookup for s2 hits (!hasSession, hasAccount) and must query only session:s2.
        Assert.False(await endedSessions.HasEndedAsync(secondSession, CancellationToken.None));
        Assert.Equal([["session:s2"]], readRecorder.QueriedKeys);

        // Both keys are now cached.
        readRecorder.Reset();
        Assert.False(await endedSessions.HasEndedAsync(secondSession, CancellationToken.None));
        Assert.Empty(readRecorder.QueriedKeys);

        // Revoking s2 evicts only session:s2; account:alice stays cached.
        await endedSessions.EndAsync("s2", signedInAt.AddSeconds(1), CancellationToken.None);
        readRecorder.Reset();

        Assert.True(await endedSessions.HasEndedAsync(secondSession, CancellationToken.None));
        Assert.Equal([["session:s2"]], readRecorder.QueriedKeys);

        // Subsequent check short-circuits from cache without querying SQL Server.
        readRecorder.Reset();
        Assert.True(await endedSessions.HasEndedAsync(secondSession, CancellationToken.None));
        Assert.Empty(readRecorder.QueriedKeys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_NotCacheStaleRead_When_SessionOrAccountEndsConcurrently(bool endAccount)
    {
        var pauseInterceptor = new PauseAfterEndedSessionsReadInterceptor();
        await using SessionsDbContext readerDb = CreateContext(pauseInterceptor);
        await readerDb.Database.MigrateAsync();
        await using SessionsDbContext writerDb = CreateContext();
        var verifyRecorder = new EndedSessionsReadRecorder();
        await using SessionsDbContext verifyDb = CreateContext(verifyRecorder);
        using var cache = new MemoryCache(new MemoryCacheOptions());

        var reader = new EndedSessions(readerDb, cache, _site.Clock);
        var writer = new EndedSessions(writerDb, cache, _site.Clock);
        var verifier = new EndedSessions(verifyDb, cache, _site.Clock);

        DateTimeOffset signedInAt = _site.Clock.GetUtcNow();
        ClaimsPrincipal user = CreatePrincipal("alice", "s1", signedInAt);

        // Start a read that captures _generation and reads empty rows before revocation occurs.
        Task<bool> inFlightRead = reader.HasEndedAsync(user, CancellationToken.None);
        await pauseInterceptor.ReadCompleted.WaitAsync(TimeSpan.FromSeconds(10));

        // Concurrently end the session or account, advancing _generation while the read is in flight.
        if (endAccount)
            await writer.EndAllAsync("alice", signedInAt.AddSeconds(1), CancellationToken.None);
        else
            await writer.EndAsync("s1", signedInAt.AddSeconds(1), CancellationToken.None);

        // Release the in-flight read; its stale result must not populate the cache.
        pauseInterceptor.Release();
        Assert.False(await inFlightRead.WaitAsync(TimeSpan.FromSeconds(10)));

        // A follow-up check must hit SQL Server and observe the revocation rather than stale cache.
        Assert.True(await verifier.HasEndedAsync(user, CancellationToken.None));
        Assert.Single(verifyRecorder.QueriedKeys);
    }

    private static ClaimsPrincipal CreatePrincipal(string accountId, string sessionId, DateTimeOffset signedInAtUtc) =>
        new(new ClaimsIdentity(
        [
            new("sub", accountId),
            new("sid", sessionId),
            new("auth_time", signedInAtUtc.ToUnixTimeSeconds().ToString())
        ]));

    private async Task RunInScopeAsync(Func<EndedSessions, Task> action)
    {
        await using AsyncServiceScope scope = _site.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<EndedSessions>());
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
    }

    private SessionsDbContext CreateContext(params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<SessionsDbContext>();
        options.UseSqlServer(_connectionString).UseModuleMigrationsHistory(SessionsDbContext.Schema);
        if (interceptors.Length > 0)
            options.AddInterceptors(interceptors);
        return new SessionsDbContext(options.Options);
    }

    private sealed class CommandCountInterceptor : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _count);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Interlocked.Increment(ref _count);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class EndedSessionsReadRecorder : DbCommandInterceptor
    {
        private readonly Lock _gate = new();
        private readonly List<string[]> _queriedKeys = [];

        public List<string[]> QueriedKeys
        {
            get
            {
                lock (_gate)
                    return [.. _queriedKeys];
            }
        }

        public void Reset()
        {
            lock (_gate)
                _queriedKeys.Clear();
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            string sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("EndedSessions", StringComparison.Ordinal))
            {
                string[] keys = command.Parameters
                    .Cast<DbParameter>()
                    .Select(parameter => parameter.Value?.ToString() ?? "")
                    .ToArray();
                lock (_gate)
                    _queriedKeys.Add(keys);
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class PauseAfterEndedSessionsReadInterceptor : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _readCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadCompleted => _readCompleted.Task;

        public void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult> DataReaderClosingAsync(
            DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
        {
            string sql = command.CommandText.TrimStart();
            if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                sql.Contains("EndedSessions", StringComparison.Ordinal))
            {
                _readCompleted.TrySetResult();
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }

            return result;
        }
    }
}
