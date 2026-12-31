using System.Net;
using CoopMarket.Modules.Refusals;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class WebsiteAccessTests : IAsyncLifetime
{
    private const string ProfilePage = "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77";

    private readonly string _connectionString;
    private WebsiteSite _site;

    public WebsiteAccessTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _site = new WebsiteSite(_connectionString);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _site.DisposeAsync();
        await using RefusalsDbContext db = RefusalRecords.OpenDatabase(_connectionString);
        await db.Database.EnsureDeletedAsync();
    }

    [Theory]
    [InlineData(ProfilePage, ProfilePage)]
    [InlineData("/buying-groups/33333333-3333-3333-3333-333333333333", "/buying-groups/33333333-3333-3333-3333-333333333333")]
    [InlineData(ProfilePage + "?tab=reviews&page=2", ProfilePage + "?tab=reviews&page=2")]
    [InlineData("/Account/Login?returnUrl=%2Fmembers%2F1", "/members/1")]
    [InlineData("/Account/Login?returnUrl=https%3A%2F%2Fevil.example", "/")]
    [InlineData("/Account/Login?returnUrl=%2F%2Fevil.example", "/")]
    [InlineData("/no-such-page", "/no-such-page")]
    public async Task Should_ReturnToThePage_When_SignInWasNeeded(string page, string expected)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();

        Uri? next = await browser.TrySignInAsync("alice", "s1", page: page);

        Assert.Equal(expected, next?.ToString());
        Assert.Empty(await RefusalRecords.ReadAsync(_connectionString));
    }

    [Theory]
    [InlineData(ProfilePage + "?tab=reviews", ProfilePage + "?tab=reviews")]
    [InlineData("/Account/Register?returnUrl=%2Flistings%2F1", "/listings/1")]
    [InlineData("/Account/Login", null)]
    public async Task Should_TellTheSignInServerWhichPageToComeBackTo(string page, string? expected)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        using HttpResponseMessage response = await browser.OpenAsync(page);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        Assert.Equal(expected, query.TryGetValue("return_page", out var sent) ? sent.ToString() : null);
    }

    [Fact]
    public async Task Should_NotStartASignIn_When_TheBrowserFetchesAnIcon()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        using HttpResponseMessage response = await browser.OpenAsync("/favicon.ico", destination: "image");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Should_ReturnToTheFormsPage_When_ItWasSentAfterTheSessionEnded()
    {
        using WebsiteBrowser browser = _site.OpenBrowser();

        Uri? next = await browser.TrySignInAsync("alice", "s1", page: "/Account/Logout?from=menu", method: HttpMethod.Post);
        Assert.Equal("/Account/Logout?from=menu", next?.ToString());

        // The sign-out form has no page of its own.
        using HttpResponseMessage response = await browser.OpenAsync(next!.ToString());
        Assert.Equal("/", response.Headers.Location?.ToString());
        Assert.True(await browser.IsSignedInAsync());
    }

    [Fact]
    public async Task Should_AskForSignIn_When_APageIsNotMarked()
    {
        await UseSiteAsync(services => services.AddSingleton<MatcherPolicy, WithoutMarks>());
        using WebsiteBrowser browser = _site.OpenBrowser();

        using HttpResponseMessage response = await browser.OpenAsync("/");

        Assert.StartsWith("https://localhost:7201/connect/authorize", response.Headers.Location?.ToString());
    }

    /// <summary>If you make a page public on purpose, add it here.</summary>
    [Fact]
    public void Should_KeepThePublicPagesToThisList()
    {
        IEnumerable<string> publicPages = _site.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => endpoint.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath)
            .OfType<string>()
            .Distinct()
            .Order(StringComparer.Ordinal);

        Assert.Equal(["/Account/AccessDenied", "/Account/Deleted", "/Account/Login", "/Account/Paused", "/Account/Register", "/Error", "/Index", 
            "/Listings/Details", "/Listings/Index", "/Projects/Details", "/Projects/Index"], publicPages);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Error")]
    [InlineData("/css/site.css")]
    [InlineData("/js/site.js")]
    [InlineData("/health")]
    [InlineData("/alive")]
    public async Task Should_AnswerWithoutSignIn(string page)
    {
        using WebsiteBrowser browser = _site.OpenBrowser();
        using HttpResponseMessage response = await browser.OpenAsync(page);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Should_ExplainAndRecordOnce_When_AMemberMayNotOpenThePage()
    {
        await UseSiteAsync(services => services.Configure<RazorPagesOptions>(options =>
            options.Conventions.AddPageApplicationModelConvention(
                "/Members/Profile", page => page.EndpointMetadata.Add(new AuthorizeAttribute { Roles = "Moderator" }))));
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");

        using HttpResponseMessage refusal = await browser.OpenAsync(ProfilePage + "?note=private");
        using HttpResponseMessage page = await browser.OpenAsync(refusal.Headers.Location!.PathAndQuery);
        string html = await page.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Contains("You can't open this page", WebUtility.HtmlDecode(html));
        Assert.Contains("Return to the <a href=\"/\">home page</a>", html);
        Assert.DoesNotContain("Moderator", html);
        RefusedRequest refused = Assert.Single(await RefusalRecords.ReadAsync(_connectionString));
        Assert.Equal(("alice", "CoopMarket.Web", "GET", ProfilePage),
            (refused.AccountId, refused.Site, refused.Method, refused.Address));
    }

    [Fact]
    public async Task Should_LeaveTheRecordToTheApi_When_TheApiRefuses()
    {
        _site.ApiStatus = HttpStatusCode.Forbidden;
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");

        using HttpResponseMessage response = await browser.OpenAsync(ProfilePage);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(await RefusalRecords.ReadAsync(_connectionString));
    }

    [Fact]
    public async Task Should_RecordRefusalAndShowAccessDenied_When_ActiveRoleForbidsBusinessPage()
    {
        await UseSiteAsync(services => services
            .AddHttpClient<CoopMarket.Web.Services.CoopMarketApiClient>()
            .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
            .ConfigurePrimaryHttpMessageHandler(() => new CustomerCommerceApi()));
        using WebsiteBrowser browser = _site.OpenBrowser();
        await browser.SignInAsync("alice", "s1");

        using HttpResponseMessage refusal = await browser.OpenAsync("/commerce/business");
        Assert.Equal(HttpStatusCode.Redirect, refusal.StatusCode);
        using HttpResponseMessage page = await browser.OpenAsync(refusal.Headers.Location!.PathAndQuery);
        string html = await page.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Contains("You can't open this page", WebUtility.HtmlDecode(html));
        RefusedRequest refused = Assert.Single(await RefusalRecords.ReadAsync(_connectionString));
        Assert.Equal(("alice", "CoopMarket.Web", "GET", "/commerce/business"),
            (refused.AccountId, refused.Site, refused.Method, refused.Address));
    }

    private sealed class CustomerCommerceApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string json = request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/commerce/me" => """{"roles":["Wholesaler","Customer"],"defaultRole":"Customer","needsBusinessProfile":true,"business":null}""",
                "/api/v1/members/me/suspension" => """{"current":null}""",
                "/api/v1/alerts/unseen" => """{"count":0}""",
                _ => "{}"
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private async Task UseSiteAsync(Action<IServiceCollection> configure)
    {
        await _site.DisposeAsync();
        _site = new WebsiteSite(_connectionString, configure);
    }

    /// <summary>Serves every page as if its author had forgotten to mark it.</summary>
    private sealed class WithoutMarks : MatcherPolicy, IEndpointSelectorPolicy
    {
        public override int Order => int.MaxValue;

        public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) => true;

        public Task ApplyAsync(HttpContext context, CandidateSet candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
                if (candidates.IsValidCandidate(i) && candidates[i].Endpoint is RouteEndpoint page)
                    candidates.ReplaceEndpoint(
                        i,
                        new RouteEndpoint(
                            page.RequestDelegate!, page.RoutePattern, page.Order,
                            new EndpointMetadataCollection(page.Metadata.Where(mark => mark is not IAllowAnonymous)),
                            page.DisplayName),
                        candidates[i].Values);
            return Task.CompletedTask;
        }
    }
}
