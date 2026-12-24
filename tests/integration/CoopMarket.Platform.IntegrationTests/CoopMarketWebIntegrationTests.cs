using System.Net;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

public sealed class CoopMarketWebIntegrationTests
{
    private const string Profile =
        """{"id":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","displayName":"Ally","joinedAtUtc":"2026-12-23T10:00:00+00:00"}""";

    private const string ProfilePath = "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_OfferSignInWithoutCallingTheApi_When_HomePageIsAnonymous(bool allowRegistration)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        string html = await GetHomePageAsync(api, user: null, allowRegistration);

        Assert.Contains("<title>Home - coop-market</title>", html);
        Assert.Contains("<h1>Welcome to coop-market</h1>", html);
        Assert.Contains(">Sign in</a>", html);
        Assert.Equal(allowRegistration, html.Contains("href=\"/Account/Register\">Create an account</a>"));
        Assert.DoesNotContain("Sign out", html);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Should_CreateAndLinkTheProfile_When_SignedIn()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile);
        string html = await GetHomePageAsync(api, Alice);

        Assert.Equal(["PUT /api/v1/members/me {\"displayName\":\"Ally\"}"], api.Requests);
        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.Contains($"href=\"{ProfilePath}\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Sign out", html);
        Assert.DoesNotContain("role=\"alert\"", html);
    }

    [Fact]
    public async Task Should_GreetWithoutCreatingAProfile_When_AccountHasNoPublicName()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile);
        string html = await GetHomePageAsync(api, "alice|api");

        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.DoesNotContain("role=\"alert\"", html);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Should_StillRenderAndSaySo_When_TheApiFails(HttpStatusCode? status)
    {
        using var api = new StubApi(status, "");
        string html = await GetHomePageAsync(api, Alice);

        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("Sign out", html);
    }

    [Fact]
    public async Task Should_ShowThePublicDetails_When_AnotherMemberOpensAProfile()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile);
        (HttpStatusCode status, string html) = await GetAsync(api, ProfilePath, "bob|api||Bob");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<h1>Ally</h1>", html);
        Assert.Contains("Joined 23 December 2026", html);
        Assert.Contains("Not yet verified", html);
        Assert.DoesNotContain("alice", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "Member not found")]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, "role=\"alert\"")]
    [InlineData(null, HttpStatusCode.ServiceUnavailable, "role=\"alert\"")]
    public async Task Should_Explain_When_ProfileCannotBeShown(HttpStatusCode? answer, HttpStatusCode expected, string message)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, ProfilePath, Alice);

        Assert.Equal(expected, status);
        Assert.Contains(message, html);
    }

    private const string Listing =
        """{"id":"11111111-1111-1111-1111-111111111111","kind":"Item","title":"Ladder","description":"Six metres <b>","area":"Cork","isAvailable":true,"publishedAtUtc":"2026-12-24T10:00:00+00:00","photoIds":["22222222-2222-2222-2222-222222222222"],"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","memberName":"Ally","isYours":true}""";

    private const string NearbyListings =
        """{"place":"Cork","listings":[{"id":"11111111-1111-1111-1111-111111111111","kind":"Item","title":"Ladder","area":"Cobh, Co. Cork","distanceKm":14,"photoId":"22222222-2222-2222-2222-222222222222","memberName":"Ally"}],"hasMore":true}""";

    private const string ListingPath = "/listings/11111111-1111-1111-1111-111111111111";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_OfferChangesOnlyToTheOwner_When_AListingIsOpened(bool isYours)
    {
        using var api = new StubApi(HttpStatusCode.OK, isYours ? Listing : Listing.Replace("\"isYours\":true", "\"isYours\":false"));
        (HttpStatusCode status, string html) = await GetAsync(api, ListingPath, Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<h1>Ladder</h1>", html);
        Assert.Contains("Six metres &lt;b&gt;", html);
        Assert.Contains($"src=\"{ListingPath}/photos/22222222-2222-2222-2222-222222222222\"", html);
        Assert.Equal(isYours, html.Contains("Mark unavailable"));
        Assert.Equal(isYours, html.Contains("Delete for good"));
    }

    [Theory]
    [InlineData(true, false, "Available to collect", true)]
    [InlineData(true, true, "Past its date", false)]
    [InlineData(false, true, "Not available at the moment", false)]
    public async Task Should_SayWhetherProduceIsStillThere(bool isAvailable, bool hasExpired, string status, bool canAsk)
    {
        string produce = Listing.Replace("\"kind\":\"Item\"", "\"kind\":\"Produce\",\"quantity\":\"3 kg\",\"useBy\":\"2026-12-30\"")
            .Replace("\"isAvailable\":true", $"\"isAvailable\":{(isAvailable ? "true" : "false")},\"hasExpired\":{(hasExpired ? "true" : "false")}");
        using var api = new StubApi(HttpStatusCode.OK, produce);
        (_, string html) = await GetAsync(api, ListingPath, user: null);

        Assert.Contains(status, html);
        Assert.Contains("3 kg. Use by 30 December 2026.", html);
        Assert.Contains("Shared by Ally.", html);
        Assert.Equal(canAsk, html.Contains(">Ask for some</summary>"));
    }

    [Theory]
    [InlineData("/listings/new", false)]
    [InlineData("/listings/new?kind=Produce", true)]
    [InlineData("/listings/new?kind=9", false)]
    public async Task Should_AskForAQuantityAndDateOnlyForProduce(string path, bool expected)
    {
        using var api = new StubApi(HttpStatusCode.ServiceUnavailable, "");
        (_, string html) = await GetAsync(api, path, Alice);

        Assert.Equal(expected, html.Contains("How much is there?"));
        Assert.Equal(expected, html.Contains(">Use by</label>"));
        Assert.Contains($"name=\"kind\" value=\"{(expected ? "Produce" : "Item")}\"", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "Listing not found")]
    [InlineData(null, HttpStatusCode.ServiceUnavailable, "role=\"alert\"")]
    public async Task Should_Explain_When_AListingCannotBeShown(HttpStatusCode? answer, HttpStatusCode expected, string message)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, ListingPath, Alice);

        Assert.Equal(expected, status);
        Assert.Contains(message, html);
    }

    [Fact]
    public async Task Should_ShowAVisitorTheListingWithoutTheProfileLink()
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false"));
        (HttpStatusCode status, string html) = await GetAsync(api, ListingPath, user: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Lent by Ally.", html);
        Assert.DoesNotContain("/members/", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Mark unavailable", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ExplainWhatAnAccountUnlocks_When_AVisitorWantsToBorrow(bool allowRegistration)
    {
        const string search = "?place=Cork&radius=50&pageNumber=2";
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false"));
        (_, string html) = await GetAsync(api, ListingPath + search, user: null, allowRegistration);

        string returnUrl = "?returnUrl=" + Uri.EscapeDataString(ListingPath + search);
        Assert.Contains(">Ask to borrow</summary>", html);
        Assert.Contains("With one, you can:", html);
        Assert.Contains($"href=\"/Account/Login{returnUrl}\">I have an account</a>", html);
        Assert.Equal(allowRegistration, html.Contains($"href=\"/Account/Register{returnUrl}\">Create an account</a>"));
        Assert.Contains($"href=\"/listings{search.Replace("&", "&amp;")}\">Back to what's near Cork</a>", html);
    }

    [Theory]
    [InlineData(Alice, true)]
    [InlineData(null, false)]
    public async Task Should_NotAskToJoin_When_ThereIsNoPoint(string? user, bool isAvailable)
    {
        using var api = new StubApi(
            HttpStatusCode.OK, isAvailable ? Listing : Listing.Replace("\"isAvailable\":true", "\"isAvailable\":false"));
        (_, string html) = await GetAsync(api, ListingPath, user);

        Assert.DoesNotContain("Ask to borrow", html);
        Assert.DoesNotContain("Back to what", html);
    }

    [Theory]
    [InlineData("/listings?place=Cork&radius=50", "radiusKm=50&page=1")]
    [InlineData("/listings?place=Cork&radius=7&pageNumber=-3", "radiusKm=25&page=1")] // changed by hand
    [InlineData("/listings?place=Cork&pageNumber=2", "radiusKm=25&page=2")]
    [InlineData("/listings?place=Cork&kind=produce", "radiusKm=25&page=1&kind=Produce")]
    [InlineData("/listings?place=Cork&kind=9", "radiusKm=25&page=1")]
    public async Task Should_ShowWhatIsNearby_When_AVisitorSearches(string path, string search)
    {
        using var api = new StubApi(HttpStatusCode.OK, NearbyListings);
        (HttpStatusCode status, string html) = await GetAsync(api, path, user: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"href=\"{ListingPath}?place=Cork&amp;radius=", html);
        Assert.Contains("Cobh, Co. Cork, about 14 km away", html);
        Assert.Contains("Lent by Ally", html);
        Assert.Contains(">More</a>", html);
        Assert.Contains($"GET /api/v1/listings/nearby?place=Cork&{search}", api.Requests);

        // Signing in comes back to the same search.
        Assert.Contains($"returnUrl={Uri.EscapeDataString(path)}\"", html);
    }

    [Theory]
    [InlineData(25, "Search within 50 km")]
    [InlineData(100, "Search anywhere")]
    [InlineData(500, "Be the first to offer something")]
    public async Task Should_OfferAWiderSearch_When_NothingIsNearby(int radius, string offer)
    {
        using var api = new StubApi(HttpStatusCode.OK, """{"place":"Cork","listings":[],"hasMore":false}""");
        (_, string html) = await GetAsync(api, $"/listings?place=Cork&radius={radius}", user: null);

        Assert.Contains("quiet around Cork", html);
        Assert.Contains(offer, html);
    }

    [Theory]
    [InlineData("/listings", null, "")]
    [InlineData("/listings", Alice, "Cork")]
    [InlineData("/listings?place=", Alice, "")]
    public async Task Should_StartFromTheMembersOwnArea(string path, string? user, string expected)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile.Replace("}", ",\"area\":\"Cork\"}"));
        await GetAsync(api, path, user);

        Assert.Equal(
            path.EndsWith('=') || expected != "" ? [$"GET /api/v1/listings/nearby?place={expected}&radiusKm=25&page=1"] : [],
            api.Requests.Where(request => request.Contains("nearby")));
    }

    [Fact]
    public async Task Should_SaySo_When_TheSearchFails()
    {
        using var api = new StubApi(HttpStatusCode.ServiceUnavailable, "");
        (_, string html) = await GetAsync(api, "/listings?place=Cork", user: null);

        Assert.Contains("role=\"alert\"", html);
        Assert.DoesNotContain("quiet around", html);
    }

    [Theory]
    [InlineData("/listings/new")]
    [InlineData(ListingPath + "/edit")]
    [InlineData("/Members/Location")]
    public async Task Should_NeedSignIn(string path)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        (HttpStatusCode status, _) = await GetAsync(api, path, user: null);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Should_NotShowAProfile_When_VisitorIsNotSignedIn()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile);
        (HttpStatusCode status, string html) = await GetAsync(api, ProfilePath, user: null);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.DoesNotContain("Ally", html);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task Should_RenderAccessibilityPrimitives_When_HomePage()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        string html = await GetHomePageAsync(api, user: null);

        Assert.Contains("<a class=\"skip-link\" href=\"#main-content\">Skip to main content</a>", html);
        Assert.Contains("<main id=\"main-content\" class=\"container main-content\" tabindex=\"-1\">", html);
        Assert.Contains("<nav class=\"nav-links\" aria-label=\"Primary\">", html);
        Assert.Matches("<a[^>]*aria-current=\"page\"[^>]*>Home</a>", html);
    }

    private const string Alice = "alice|api||Ally";

    private static async Task<string> GetHomePageAsync(StubApi api, string? user, bool allowRegistration = true)
    {
        (HttpStatusCode status, string html) = await GetAsync(api, "/", user, allowRegistration);
        Assert.Equal(HttpStatusCode.OK, status);
        return html;
    }

    /// <param name="api">Answers the website's calls.</param>
    /// <param name="path">The page to open.</param>
    /// <param name="user">See <see cref="TestAuthHandler" />, or null for a visitor.</param>
    /// <param name="allowRegistration">The website's setting.</param>
    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(
        StubApi api, string path, string? user, bool allowRegistration = true)
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory =
            new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Accounts:AllowRegistration", allowRegistration.ToString());
                builder.WithoutModuleDatabases();
                builder.UseTestAuthentication();
                builder.ConfigureTestServices(services => services
                    .AddHttpClient<CoopMarketApiClient>()
                    .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                    .ConfigurePrimaryHttpMessageHandler(() => api));
            });
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        if (user is not null)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);

        using HttpResponseMessage response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Gives every call the same answer, or fails to connect when there is no status.</summary>
    private sealed class StubApi(HttpStatusCode? status, string json) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : " " + await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri?.PathAndQuery}{body}");
            return status is null
                ? throw new HttpRequestException()
                : new HttpResponseMessage(status.Value)
                {
                    Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
                };
        }
    }
}
