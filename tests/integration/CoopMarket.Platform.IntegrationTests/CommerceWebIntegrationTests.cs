using System.Net;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

public sealed class CommerceWebIntegrationTests
{
    private const string Alice = "alice|api||Ally";
    private const string ProfileJson =
        """{"id":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","displayName":"Ally","joinedAtUtc":"2026-12-23T10:00:00+00:00","isYou":true}""";
    private const string EmptyCommerceJson =
        """{"roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}""";
    private const string IncompleteWholesalerJson =
        """{"roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"","isNotVatRegistered":false,"vatNumber":null,"addressLine1":"","addressLine2":null,"place":"Cobh, Co. Cork","postcode":null,"isComplete":false,"missingFields":["contactEmail","vat","addressLine1"],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:00:00+00:00"}}""";
    private const string CompleteWholesalerJson =
        """{"roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true,"missingFields":[],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:05:00+00:00"}}""";
    private const string ChangesJson =
        """[{"id":"22222222-2222-2222-2222-222222222222","changedAtUtc":"2026-12-26T12:05:00+00:00","changedFields":"VAT number","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true}]""";

    [Theory]
    [InlineData("/commerce/roles")]
    [InlineData("/commerce/business")]
    public async Task Should_RequireSignIn(string path)
    {
        using var api = new StubApi();
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, user: null);

        using HttpResponseMessage response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/commerce/roles")]
    [InlineData("/commerce/business")]
    public async Task Should_RedirectSuspendedMemberToSuspensionPage(string path)
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/members/me/suspension"] = (HttpStatusCode.OK, """{"current":{"reason":"Paused","startedAtUtc":"2026-12-20T10:00:00+00:00","contactEmail":"help@example.com"}}""") }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        using HttpResponseMessage response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Suspension", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_OfferMarketplaceRolesOnHomeAndOwnProfile()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, EmptyCommerceJson),
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77"] = (HttpStatusCode.OK, ProfileJson),
                ["/api/v1/listings"] = (HttpStatusCode.OK, """{"listings":[],"hasMore":false}"""),
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] = (HttpStatusCode.OK, """{"summary":null,"reviews":[],"hasMore":false}"""),
                ["/api/v1/members/me/verifications"] = (HttpStatusCode.OK, """{"summary":null,"area":null,"latest":null}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");
        Assert.Contains("Choose marketplace roles", home);
        Assert.Contains("href=\"/commerce/roles\"", home, StringComparison.OrdinalIgnoreCase);

        string profile = await client.GetStringAsync("/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77");
        Assert.Contains("Marketplace roles", profile);
        Assert.Contains("href=\"/commerce/roles\"", profile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"/commerce/business\"", profile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_ShowBusinessLinkOnHomeAndOwnProfile_When_MemberNeedsBusinessProfile()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, IncompleteWholesalerJson),
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77"] = (HttpStatusCode.OK, ProfileJson),
                ["/api/v1/listings"] = (HttpStatusCode.OK, """{"listings":[],"hasMore":false}"""),
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] = (HttpStatusCode.OK, """{"summary":null,"reviews":[],"hasMore":false}"""),
                ["/api/v1/members/me/verifications"] = (HttpStatusCode.OK, """{"summary":null,"area":null,"latest":null}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");
        Assert.Contains("Wholesaler", home);
        Assert.Contains("Complete your business profile", home);

        string profile = await client.GetStringAsync("/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77");
        Assert.Contains("Business profile", profile);
        Assert.Contains("href=\"/commerce/business\"", profile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_RenderRolesPageWithDescriptionsAndLockExistingRoles()
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, IncompleteWholesalerJson) }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = await client.GetStringAsync("/commerce/roles");

        Assert.Contains("Marketplace roles", html);
        Assert.Contains("Wholesaler", html);
        Assert.Contains("Retailer", html);
        Assert.Contains("Salesperson", html);
        Assert.Contains("Customer", html);
        Assert.Contains("optional", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no business profile or VAT number required", html);
        Assert.Contains("(already added)", html);
        Assert.Contains("disabled=\"disabled\"", html);
        Assert.Contains("href=\"/commerce/business\"", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_RedirectNonBusinessRoleAwayFromBusinessPage()
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, EmptyCommerceJson) }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        using HttpResponseMessage response = await client.GetAsync("/commerce/business");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/commerce/roles", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_ShowPublicVisibilityWarningMissingFieldsAndHistoryOnBusinessPage()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, IncompleteWholesalerJson),
                ["/api/v1/commerce/me/business/changes"] = (HttpStatusCode.OK, ChangesJson)
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = await client.GetStringAsync("/commerce/business");

        int warningIndex = html.IndexOf("Shown publicly:", StringComparison.Ordinal);
        int formIndex = html.IndexOf("<form method=\"post\" class=\"form-stack\"", StringComparison.Ordinal);
        Assert.True(warningIndex > 0 && warningIndex < formIndex);
        Assert.Contains("sole trader", html);
        Assert.Contains("home address", html);
        Assert.Contains("I'm not registered for VAT", System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains("IE, XI or GB", html);
        Assert.Contains("Unfinished:", html);
        Assert.Contains("Contact email", html);
        Assert.Contains("GeoNames", html);
        Assert.Contains("Change history (1)", html);
        Assert.Contains("VAT number", html);
    }

    [Fact]
    public async Task Should_ShowCompleteMessageWhenBusinessProfileIsComplete()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/commerce/me/business/changes"] = (HttpStatusCode.OK, ChangesJson)
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = await client.GetStringAsync("/commerce/business");

        Assert.Contains("Your business profile is complete.", html);
    }

    private static WebApplicationFactory<CoopMarketWebEntryPoint> CreateFactory(StubApi api) =>
        new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.WithoutModuleDatabases();
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services => services
                .AddHttpClient<CoopMarketApiClient>()
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                .ConfigurePrimaryHttpMessageHandler(() => api));
        });

    private static HttpClient CreateClient(WebApplicationFactory<CoopMarketWebEntryPoint> factory, string? user)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        if (user is not null)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private sealed class StubApi : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Json)> Responses { get; } = new()
        {
            ["/api/v1/members/me"] = (HttpStatusCode.OK, ProfileJson),
            ["/api/v1/members/me/suspension"] = (HttpStatusCode.OK, """{"current":null}"""),
            ["/api/v1/alerts/unseen"] = (HttpStatusCode.OK, """{"count":0}"""),
            ["/api/v1/places"] = (HttpStatusCode.OK, """["Cork","Cobh, Co. Cork"]"""),
            ["/api/v1/commerce/me/business/changes"] = (HttpStatusCode.OK, "[]")
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (HttpStatusCode status, string json) = Responses.TryGetValue(request.RequestUri!.AbsolutePath, out var found)
                ? found
                : (HttpStatusCode.NotFound, "{}");
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
