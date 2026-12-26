using System.Net;
using System.Text.RegularExpressions;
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
    private const string MultiRoleJson =
        """{"roles":["Wholesaler","Customer"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true,"missingFields":[],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:05:00+00:00"}}""";
    private const string ChangesJson =
        """[{"id":"22222222-2222-2222-2222-222222222222","changedAtUtc":"2026-12-26T12:05:00+00:00","changedFields":"VAT number","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true}]""";

    [Theory]
    [InlineData("/commerce/roles")]
    [InlineData("/commerce/business")]
    [InlineData("/commerce/switch-role?role=Customer")]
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
        Assert.DoesNotContain("role-switcher", home);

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
        // Single-role members do not see the role switcher.
        Assert.DoesNotContain("role-switcher", home);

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

    [Theory]
    [InlineData(EmptyCommerceJson)]
    [InlineData("""{"roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}""")]
    [InlineData("""{"roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}""")]
    public async Task Should_ForbidNonBusinessActiveRoleFromBusinessPage(string commerceJson)
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, commerceJson) }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        using HttpResponseMessage response = await client.GetAsync("/commerce/business");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Should_ShowOneClickSwitcherOnNonFormPages_AndWarningLinkOnFormPages()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, MultiRoleJson),
                ["/api/v1/commerce/me/business/changes"] = (HttpStatusCode.OK, ChangesJson)
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        // Non-form page uses direct POST form (one-click switch).
        string home = await client.GetStringAsync("/");
        Assert.Contains("Role: Wholesaler", home);
        Assert.Contains("action=\"/commerce/switch-role\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(">Switch to Customer</button>", home);

        // Form page links to the intermediate confirmation page.
        string business = await client.GetStringAsync("/commerce/business");
        Assert.Contains("Role: Wholesaler", business);
        Assert.Contains("href=\"/commerce/switch-role?role=Customer&amp;returnUrl=%2Fcommerce%2Fbusiness\"", business, StringComparison.OrdinalIgnoreCase);

        string warning = await client.GetStringAsync("/commerce/switch-role?role=Customer&returnUrl=%2Fcommerce%2Fbusiness");
        Assert.Contains("Switch to Customer?", warning);
        Assert.Contains("Any unsaved input on the previous page will be lost", warning);
        Assert.Contains("href=\"/commerce/business\">Go back</a>", warning);
    }

    [Fact]
    public async Task Should_SwitchActiveRolePropagateHeaderEnforcePermissionsAndRestoreContext()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, MultiRoleJson),
                ["/api/v1/commerce/me/business/changes"] = (HttpStatusCode.OK, ChangesJson),
                ["/api/v1/listings/nearby"] = (HttpStatusCode.OK, """{"place":"Cork","listings":[],"hasMore":false}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        // 1. Switch from Wholesaler to Customer while on /commerce/business.
        string home = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        string token = ExtractToken(home);
        using HttpResponseMessage switchToCustomer = await SendFormAsync(
            client, cookies, "/commerce/switch-role",
            new() { ["role"] = "Customer", ["returnUrl"] = "/", ["__RequestVerificationToken"] = token });
        Assert.Equal(HttpStatusCode.Redirect, switchToCustomer.StatusCode);
        Assert.Equal("/", switchToCustomer.Headers.Location?.OriginalString);
        Assert.Contains(cookies.GetAllCookies(), c => c.Name == RoleSessionCookie.CookieName);

        // 2. Subsequent requests send X-Active-Role: Customer and /commerce/business is forbidden.
        api.ActiveRoleHeaders.Clear();
        string customerHome = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        Assert.Contains("Role: Customer", customerHome);
        Assert.DoesNotContain("href=\"/commerce/business\"", customerHome, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Customer", api.ActiveRoleHeaders);

        using HttpResponseMessage forbiddenBusiness = await SendRawAsync(client, cookies, HttpMethod.Get, "/commerce/business");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenBusiness.StatusCode);

        // 3. Visit a listings search as Customer, switch to Wholesaler, then back to Customer -> URL is restored.
        string searchUrl = "/listings?place=Cork&radius=50";
        string searchHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, searchUrl);
        using HttpResponseMessage switchToWholesaler = await SendFormAsync(
            client, cookies, "/commerce/switch-role",
            new() { ["role"] = "Wholesaler", ["returnUrl"] = searchUrl, ["__RequestVerificationToken"] = ExtractToken(searchHtml) });
        Assert.Equal(HttpStatusCode.Redirect, switchToWholesaler.StatusCode);
        Assert.Equal("/", switchToWholesaler.Headers.Location?.OriginalString);

        // Business page works again immediately without re-login.
        using HttpResponseMessage businessOk = await SendRawAsync(client, cookies, HttpMethod.Get, "/commerce/business");
        Assert.Equal(HttpStatusCode.OK, businessOk.StatusCode);

        string wholesalerHome = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        using HttpResponseMessage switchBack = await SendFormAsync(
            client, cookies, "/commerce/switch-role",
            new() { ["role"] = "Customer", ["returnUrl"] = "/commerce/business", ["__RequestVerificationToken"] = ExtractToken(wholesalerHome) });
        Assert.Equal(HttpStatusCode.Redirect, switchBack.StatusCode);
        Assert.Equal(searchUrl, switchBack.Headers.Location?.OriginalString);

        // 4. Attempting to switch to an unheld role is forbidden.
        using HttpResponseMessage forbiddenSwitch = await SendFormAsync(
            client, cookies, "/commerce/switch-role",
            new() { ["role"] = "Salesperson", ["returnUrl"] = "/", ["__RequestVerificationToken"] = ExtractToken(wholesalerHome) });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenSwitch.StatusCode);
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
        Assert.Contains("I'm not registered for VAT", WebUtility.HtmlDecode(html));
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
                .ConfigurePrimaryHttpMessageHandler(() => api)
                .AddHttpMessageHandler<ActiveRoleHeaderHandler>());
        });

    private static HttpClient CreateClient(WebApplicationFactory<CoopMarketWebEntryPoint> factory, string? user)
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        if (user is not null)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private static async Task<HttpResponseMessage> SendRawAsync(
        HttpClient client, CookieContainer cookies, HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        string cookieHeader = cookies.GetCookieHeader(new Uri("https://localhost:7203"));
        if (!string.IsNullOrEmpty(cookieHeader))
            request.Headers.Add("Cookie", cookieHeader);
        HttpResponseMessage response = await client.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? setCookies))
            foreach (string header in setCookies)
                cookies.SetCookies(new Uri("https://localhost:7203"), header);
        return response;
    }

    private static async Task<string> SendWithCookiesAsync(
        HttpClient client, CookieContainer cookies, HttpMethod method, string path)
    {
        using HttpResponseMessage response = await SendRawAsync(client, cookies, method, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<HttpResponseMessage> SendFormAsync(
        HttpClient client, CookieContainer cookies, string path, Dictionary<string, string> fields) =>
        SendRawAsync(client, cookies, HttpMethod.Post, path, new FormUrlEncodedContent(fields));

    private static string ExtractToken(string html)
    {
        Match match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    private sealed class StubApi : HttpMessageHandler
    {
        public List<string?> ActiveRoleHeaders { get; } = [];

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
            ActiveRoleHeaders.Add(request.Headers.TryGetValues(RoleSessionCookie.ActiveRoleHeader, out var values)
                ? string.Join(",", values)
                : null);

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
