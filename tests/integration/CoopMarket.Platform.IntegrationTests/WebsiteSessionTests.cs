using System.Net;
using CoopMarket.Modules;
using CoopMarket.Web;
using CoopMarket.Web.Sessions.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class WebsiteSessionTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly WebsiteSite _site;

    public WebsiteSessionTests(SqlServerFixture sqlServer)
    {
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
        Assert.Equal(["session:s2", "session:s3"],
            await db.EndedSessions.Select(ended => ended.Key).Order().ToListAsync());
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

    private SessionsDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<SessionsDbContext>();
        options.UseSqlServer(_connectionString).UseModuleMigrationsHistory(SessionsDbContext.Schema);
        return new SessionsDbContext(options.Options);
    }
}
