using System.Net;
using System.Text.Json;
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
    private const string MemberId = "0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77";
    private const string ProfileJson =
        """{"id":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","displayName":"Ally","joinedAtUtc":"2026-12-23T10:00:00+00:00","isYou":true}""";
    private const string EmptyCommerceJson =
        """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}""";
    private const string IncompleteWholesalerJson =
        """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"","isNotVatRegistered":false,"vatNumber":null,"addressLine1":"","addressLine2":null,"place":"Cobh, Co. Cork","postcode":null,"isComplete":false,"missingFields":["contactEmail","vat","addressLine1"],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:00:00+00:00"}}""";
    private const string CompleteWholesalerJson =
        """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true,"missingFields":[],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:05:00+00:00"}}""";
    private const string MultiRoleJson =
        """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Wholesaler","Customer"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true,"missingFields":[],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:05:00+00:00"}}""";
    private const string ChangesJson =
        """[{"id":"22222222-2222-2222-2222-222222222222","changedAtUtc":"2026-12-26T12:05:00+00:00","changedFields":"VAT number","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true}]""";

    [Theory]
    [InlineData("/commerce/roles")]
    [InlineData("/products")]
    [InlineData("/commerce/business")]
    [InlineData("/commerce/affiliations")]
    [InlineData("/commerce/wholesalers")]
    [InlineData("/commerce/switch-role?role=Customer")]
    [InlineData("/account/settings")]
    [InlineData("/account/notifications")]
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
    [InlineData("/products")]
    [InlineData("/commerce/business")]
    [InlineData("/commerce/affiliations")]
    [InlineData("/commerce/wholesalers")]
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
                [$"/api/v1/members/{MemberId}"] = (HttpStatusCode.OK, ProfileJson),
                ["/api/v1/listings"] = (HttpStatusCode.OK, """{"listings":[],"hasMore":false}"""),
                [$"/api/v1/members/{MemberId}/reviews"] = (HttpStatusCode.OK, """{"summary":null,"reviews":[],"hasMore":false}"""),
                ["/api/v1/members/me/verifications"] = (HttpStatusCode.OK, """{"summary":null,"area":null,"latest":null}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");
        Assert.Contains("Choose marketplace roles", home);
        Assert.Contains("href=\"/commerce/roles\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("role-pill--member", home);
        Assert.DoesNotContain(">Switch role<", home);
        Assert.Contains($"/members/{MemberId}", home);
        Assert.Contains("href=\"/account/settings\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(">Local sharing</a>", home);
        Assert.Contains("No recent notifications.", home);
        Assert.Contains(">See all</a>", home);

        string profile = await client.GetStringAsync($"/members/{MemberId}");
        Assert.Contains("Marketplace roles", profile);
        Assert.Contains("href=\"/commerce/roles\"", profile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"/Account/Manage?client=coopmarket-web&amp;returnPage=%2Fmembers%2F{MemberId}", profile);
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
                [$"/api/v1/members/{MemberId}"] = (HttpStatusCode.OK, ProfileJson),
                ["/api/v1/listings"] = (HttpStatusCode.OK, """{"listings":[],"hasMore":false}"""),
                [$"/api/v1/members/{MemberId}/reviews"] = (HttpStatusCode.OK, """{"summary":null,"reviews":[],"hasMore":false}"""),
                ["/api/v1/members/me/verifications"] = (HttpStatusCode.OK, """{"summary":null,"area":null,"latest":null}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");
        Assert.Contains("role-pill--wholesaler", home);
        AssertWelcomeBeforeDashboard(home, "Wholesaler");
        Assert.Contains("Complete your business profile", home);
        Assert.Contains("2 of 5 complete", home);
        Assert.Contains("View your checklist", home);
        Assert.Contains("Prepare draft products", home);
        // Single-role members do not see switch controls.
        Assert.DoesNotContain("Switch to ", home);

        string profile = await client.GetStringAsync($"/members/{MemberId}");
        Assert.Contains("Business profile", profile);
        Assert.Contains("href=\"/commerce/business\"", profile, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Wholesaler", "View all salespeople")]
    [InlineData("Customer", "Add your town or village")]
    [InlineData("Retailer", "You can browse now")]
    [InlineData("Salesperson", "Find businesses to represent")]
    public async Task Should_ShowActiveDashboardForCompletedSellerAndOtherRoles(string role, string action)
    {
        var profile = role == "Wholesaler" ? CompleteWholesalerJson :
            IncompleteWholesalerJson.Replace("Wholesaler", role, StringComparison.Ordinal);
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, profile) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string home = await client.GetStringAsync("/");
        AssertWelcomeBeforeDashboard(home, role);
        Assert.Contains(action, home);
        Assert.DoesNotContain("View your checklist", home);
    }

    private static void AssertWelcomeBeforeDashboard(string html, string role)
    {
        string main = Regex.Match(html, "<main\\b.*?</main>", RegexOptions.Singleline).Value;
        Assert.Single(Regex.Matches(main, "<h1\\b"));
        Assert.Equal("<h1>Welcome", Regex.Match(main, "<h[1-6]\\b[^>]*>\\w+").Value);
        Assert.Contains($"<h2>{role} dashboard</h2>", main);
    }

    [Fact]
    public async Task Should_ShowQueuesAndSales_OnTheWholesalerDashboard()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/orders/sales"] = (HttpStatusCode.OK, $$"""{"waitingCount":7,"waiting":[{{OrderJson("Bobby", "Placed")}}],"revenue":1250,"revenueBefore":1000,"bestSellers":[{"name":"Carrots","quantity":42}]}"""),
                ["/api/v1/catalogue/me/low-stock"] = (HttpStatusCode.OK, """{"count":6,"products":[{"id":"99999999-9999-9999-9999-999999999999","name":"Parsnips","sellable":3,"lowStockThreshold":10}]}"""),
                ["/api/v1/commerce/me/affiliations"] = (HttpStatusCode.OK, $$"""{"businessId":null,"businessName":null,"isBusinessComplete":true,"pending":[{{string.Join(",", Enumerable.Range(1, 6).Select(RequestJson))}}],"active":[]}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string home = await client.GetStringAsync("/");

        Assert.Equal(["7", "6", "6"], Regex.Matches(home, "<h3>.*?class=\"count\">(\\d+)<").Select(match => match.Groups[1].Value));
        Assert.True(home.IndexOf("Pending orders", StringComparison.Ordinal) < home.IndexOf("Low stock alerts", StringComparison.Ordinal));
        Assert.True(home.IndexOf("Low stock alerts", StringComparison.Ordinal) < home.IndexOf("Affiliation requests", StringComparison.Ordinal));
        foreach (string shown in new[]
                 {
                     "Order 1002", "Bobby", "€1,234.50", "/orders/received?status=Placed", "3 left", "alert at 10",
                     "/products/99999999-9999-9999-9999-999999999999/inventory", "/products?low=true", "Rep 5", "€1,250.00",
                     "25% more than by this day last month.", "Carrots", "42 sold", "/commerce/affiliations?handler=Accept"
                 })
            Assert.Contains(shown, home, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Rep 6", home);

        static string RequestJson(int number) =>
            $$"""{"id":"{{Guid.NewGuid()}}","salespersonMemberId":"{{Guid.NewGuid()}}","salespersonName":"Rep {{number}}","status":"Pending","note":null,"requestedAtUtc":"2026-12-26T12:00:00+00:00","decidedAtUtc":null}""";
    }

    [Fact]
    public async Task Should_KeepThreePanels_When_NothingWaitsForAWholesaler()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/orders/sales"] = (HttpStatusCode.OK, """{"waitingCount":0,"waiting":[],"revenue":0,"revenueBefore":0,"bestSellers":[]}"""),
                ["/api/v1/catalogue/me/low-stock"] = (HttpStatusCode.OK, """{"count":0,"products":[]}"""),
                ["/api/v1/commerce/me/affiliations"] = (HttpStatusCode.OK, """{"businessId":null,"businessName":null,"isBusinessComplete":true,"pending":[],"active":[]}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string home = await client.GetStringAsync("/");
        Assert.Equal(["0", "0", "0"], Regex.Matches(home, "<h3>.*?class=\"count\">(\\d+)<").Select(match => match.Groups[1].Value));
        foreach (string calm in new[] { "No orders are waiting for you.", "Nothing you sell is running out.", "No salespeople are waiting", "No sales yet this month." })
            Assert.Contains(calm, home);
    }

    [Theory]
    [InlineData("Pay", "Pay Market farm for order 1002", "+2 more pending")]
    [InlineData("OnItsWay", "Follow this order", null)]
    [InlineData("Nothing", "Nothing needs you right now.", null)]
    public async Task Should_AdaptTheRetailerDashboard(string state, string expected, string? more)
    {
        string order = OrderJson("Market farm", "Dispatched");
        string pending = state == "Pay"
            ? string.Join(",", new[] { "Pay", "Send", "Confirm" }.Select(task => $$"""{"task":"{{task}}","order":{{order}}}"""))
            : "";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Retailer", StringComparison.Ordinal)),
                ["/api/v1/orders/purchases"] = (HttpStatusCode.OK, $$"""{"pendingCount":{{(pending == "" ? 0 : 3)}},"pending":[{{pending}}],"onItsWay":{{(state == "Nothing" ? "null" : order)}}}"""),
                ["/api/v1/orders/suggested-wholesalers"] = (HttpStatusCode.OK, """{"county":"Cork","wholesalers":[{"id":"88888888-8888-8888-8888-888888888888","name":"Shannon Foods","place":"Limerick","products":3,"rating":{"count":2,"average":4.5}}]}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string home = await client.GetStringAsync("/");
        Assert.Contains(expected, home);
        if (more is null)
            Assert.DoesNotContain("more pending", home);
        else
            Assert.Contains(more, home);
        Assert.Equal(state != "OnItsWay", !home.Contains("Follow this order", StringComparison.Ordinal));
        Assert.Contains("/catalogue/sellers/88888888-8888-8888-8888-888888888888/Wholesaler", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("They deliver to Co. Cork", home);
        Assert.Contains("4.5 out of 5 (2 ratings)", home);
    }

    [Theory]
    [InlineData("Customer")]
    [InlineData("Retailer")]
    public async Task Should_PutFrequentCategoriesBeforeTheFullBrowser(string role)
    {
        const string discovery = """
            {
              "purchases":{"pendingCount":0,"pending":[],"onItsWay":null},
              "wholesalers":[],"picks":[],"retailers":[],
              "categories":[{"id":"77777777-7777-7777-7777-777777777777","name":"Food","productCount":4}],
              "frequentCategories":[{"id":"66666666-6666-6666-6666-666666666666","name":"Citrus","productCount":2}],
              "branches":[
                {"id":"77777777-7777-7777-7777-777777777777","name":"Food","children":[
                  {"id":"66666666-6666-6666-6666-666666666666","name":"Citrus","productCount":2}]},
                {"id":"66666666-6666-6666-6666-666666666666","name":"Citrus","children":[
                  {"id":"55555555-5555-5555-5555-555555555555","name":"Oranges","productCount":1}]}
              ]
            }
            """;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", role, StringComparison.Ordinal)),
                ["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK, discovery),
                ["/api/v1/orders/suggested-wholesalers"] = (HttpStatusCode.OK, discovery),
                ["/api/v1/orders/purchases"] = (HttpStatusCode.OK, """{"pendingCount":0,"pending":[]}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);

        var cookies = new CookieContainer();
        string home = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        Assert.Contains("Frequent categories", home);
        Assert.Contains("/catalogue?category=66666666-6666-6666-6666-666666666666", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Citrus", home);
        Assert.True(home.IndexOf("Citrus", StringComparison.Ordinal) < home.IndexOf("Browse by category", StringComparison.Ordinal));
        const string parent = "77777777-7777-7777-7777-777777777777";
        Assert.Contains($"data-children=\"{parent}\"", home);
        Assert.Contains($"<template id=\"children-{parent}\">", home);
        Assert.Contains("data-category-back", home);
        Assert.Contains("/catalogue?category=55555555-5555-5555-5555-555555555555", home, StringComparison.OrdinalIgnoreCase);

        api.Respond = request => request.Method == HttpMethod.Post &&
            request.RequestUri!.AbsolutePath == $"/api/v1/catalogue/categories/{parent}/visits"
            ? (HttpStatusCode.NoContent, "") : null;
        const string visit = "/catalogue?handler=Visit";
        using var rejected = await SendFormAsync(client, cookies, visit, new() { ["id"] = parent });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var recorded = await SendFormAsync(client, cookies, visit,
            new() { ["id"] = parent, ["__RequestVerificationToken"] = ExtractToken(home) });
        Assert.Equal(HttpStatusCode.NoContent, recorded.StatusCode);
    }

    [Fact]
    public async Task Should_RenderCustomerDashboardWithGreetingSearchCategoriesNewsFeedAndTabs()
    {
        const string categoryId = "77777777-7777-7777-7777-777777777777";
        const string pickId = "66666666-6666-6666-6666-666666666666";
        const string imageId = "55555555-5555-5555-5555-555555555555";
        const string retailerId = "44444444-4444-4444-4444-444444444444";
        string customerJson = CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal);
        string emptyDashboardJson = $$"""
            {
              "purchases":{"pendingCount":0,"pending":[],"onItsWay":null},
              "orderCount":0,
              "county":"Cork",
              "categories":[{"id":"{{categoryId}}","name":"Fresh Produce","productCount":4}],
              "picks":[{"id":"{{pickId}}","name":"Organic Apples","imageId":"{{imageId}}","sellerName":"Corner Grocer","unitPrice":3.50,"vatLabel":"Includes VAT","unit":"bag"}],
              "retailers":[{"id":"{{retailerId}}","name":"Corner Grocer","place":"Cork","products":4,"rating":{"count":3,"average":4.7} }]
            }
            """;

        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, customerJson),
                ["/api/v1/cart/count"] = (HttpStatusCode.OK, """{"count":0}"""),
                ["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK, emptyDashboardJson)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");
        AssertWelcomeBeforeDashboard(home, "Customer");
        Assert.Contains("Welcome back, Ally", home);
        Assert.Contains("action=\"/catalogue\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("name=\"q\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No orders yet — start shopping", home);
        Assert.Contains("Suggested buying groups", home);
        Assert.Contains("No matching groups are recruiting", home);
        Assert.Matches("class=\"count\">0<", home);
        Assert.Contains("Browse by category", home);
        Assert.DoesNotContain("Frequent categories", home);
        Assert.Contains($"/catalogue?category={categoryId}", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("→", home);
        Assert.Contains("News feed", home);
        Assert.Contains("No updates from local sellers yet.", home);
        Assert.Contains("href=\"/news\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.True(home.IndexOf("categories-heading", StringComparison.Ordinal) <
            home.IndexOf("news-feed-heading", StringComparison.Ordinal));
        Assert.Contains("id=\"tab-picks\"", home);
        Assert.Contains("aria-selected=\"true\" aria-controls=\"panel-picks\"", home);
        Assert.Contains($"/catalogue/products/{pickId}/images/{imageId}", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Organic Apples", home);
        Assert.Contains("€3.50", home);

        const string update = """
            {"id":"66666666-6666-6666-6666-666666666666","name":"Sale apples","sellerName":"Corner Grocer",
             "listedOn":"2026-03-01","unitPrice":2.50,"vatLabel":"Includes VAT","unit":"bag","saleUntil":"2026-03-15"}
            """;
        api.Responses["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK,
            emptyDashboardJson.Replace("\"picks\":", $"\"news\":[{update}],\"picks\":", StringComparison.Ordinal));
        api.Responses["/api/v1/orders/customer-news"] = (HttpStatusCode.OK, $$"""{"items":[{{update}}],"hasMore":true}""");
        string preview = await client.GetStringAsync("/");
        Assert.Contains("news-preview", preview);
        Assert.Contains("Sale apples", preview);
        string feed = await client.GetStringAsync("/news");
        Assert.Contains("Sale through 15 Mar 2026", feed);
        Assert.Contains("€2.50", feed);
        Assert.Contains($"/catalogue/{pickId}", feed);
        Assert.Contains("/news?number=2", feed, StringComparison.OrdinalIgnoreCase);

        string retailersTab = await client.GetStringAsync("/?tab=retailers");
        Assert.Contains("aria-selected=\"true\" aria-controls=\"panel-retailers\"", retailersTab);
        Assert.Contains($"/catalogue/sellers/{retailerId}/Retailer", retailersTab, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Corner Grocer", retailersTab);
        Assert.Contains("4.7 out of 5 (3 ratings)", retailersTab);

        string order = OrderJson("Corner Grocer", "Dispatched");
        string pendingDashboardJson = $$"""
            {
              "purchases":{"pendingCount":2,"pending":[{"task":"Pay","order":{{order}} },{"task":"Confirm","order":{{order}} }],"onItsWay":{{order}} },
              "orderCount":2,
              "county":"Cork",
              "categories":[],
              "picks":[],
              "retailers":[]
            }
            """;
        using var pendingApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, customerJson),
                ["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK, pendingDashboardJson)
            }
        };
        await using var pendingFactory = CreateFactory(pendingApi);
        using var pendingClient = CreateClient(pendingFactory, Alice);
        string pendingHome = await pendingClient.GetStringAsync("/");
        Assert.Contains("Pay Corner Grocer for order 1002", pendingHome);
        Assert.Contains("+1 more pending", pendingHome);

        string transitDashboardJson = $$"""
            {
              "purchases":{"pendingCount":0,"pending":[],"onItsWay":{{order}} },
              "orderCount":1,
              "county":"Cork",
              "categories":[],
              "picks":[],
              "retailers":[]
            }
            """;
        using var transitApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, customerJson),
                ["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK, transitDashboardJson)
            }
        };
        await using var transitFactory = CreateFactory(transitApi);
        using var transitClient = CreateClient(transitFactory, Alice);
        string transitHome = await transitClient.GetStringAsync("/");
        Assert.Contains("Follow this order", transitHome);
        Assert.Contains("Suggested buying groups", transitHome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_LetASalespersonManageProducts_OnlyForWholesalersTheyRepresent(bool represents)
    {
        const string farm = "88888888-8888-8888-8888-888888888888", carrots = "99999999-9999-9999-9999-999999999999";
        string active = represents
            ? $$"""{"id":"{{Guid.NewGuid()}}","businessId":"{{farm}}","businessName":"Shannon Foods","place":"Limerick","status":"Accepted","note":null,"requestedAtUtc":"2026-12-25T12:00:00+00:00","decidedAtUtc":"2026-12-26T10:00:00+00:00"}"""
            : "";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/commerce/me/wholesalers"] = (HttpStatusCode.OK, $$"""{"active":[{{active}}],"pending":[]}"""),
                ["/api/v1/commerce/wholesalers"] = (HttpStatusCode.OK, """{"wholesalers":[],"hasMore":false}"""),
                ["/api/v1/catalogue/me/products"] = represents
                    ? (HttpStatusCode.OK, $$"""{"complete":true,"represents":"Shannon Foods","categories":[],"products":[{"id":"{{carrots}}","name":"Carrots","sku":"C1","unit":"box","minimumOrderQuantity":1,"categoryId":"{{farm}}","state":"Draft","publishOnCompletion":false,"description":"Fresh","version":"AA==","imageIds":[],"sellable":3,"stockStatus":"Low stock"}]}""")
                    : (HttpStatusCode.Forbidden, "{}"),
                [$"/api/v1/catalogue/me/products/{carrots}/changes"] = (HttpStatusCode.OK, """[{"kind":"Created","by":"Sam","atUtc":"2026-12-26T12:00:00+00:00"},{"kind":"Published","by":null,"atUtc":"2026-12-26T12:00:00+00:00"}]""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string link = $"/products?business={farm}";
        string home = await client.GetStringAsync("/"), wholesalers = await client.GetStringAsync("/commerce/wholesalers");
        Assert.Equal(represents, home.Contains(link, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(represents, wholesalers.Contains(link, StringComparison.OrdinalIgnoreCase));
        using (HttpResponseMessage unchosen = await client.GetAsync("/products"))
            Assert.Equal("/commerce/wholesalers", unchosen.Headers.Location?.OriginalString, ignoreCase: true);
        using HttpResponseMessage response = await client.GetAsync($"/products?business={farm}&edit={carrots}");
        if (!represents)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            return;
        }

        string page = await response.Content.ReadAsStringAsync();
        Assert.Contains("Products of Shannon Foods", page);
        Assert.Contains("Created by Sam", page);
        Assert.Contains("Published by a former member", page);
        Assert.DoesNotContain("Delete product", page);
        Assert.DoesNotContain("Delivery and collection", page);
        Assert.All(
            Regex.Matches(page, "<form method=\"post\"[^>]*action=\"(/products[^\"]*)\"", RegexOptions.IgnoreCase),
            form => Assert.Contains($"business={farm}", form.Groups[1].Value));
    }

    private static string OrderJson(string other, string status) =>
        $$"""{"id":"{{Guid.NewGuid()}}","number":1002,"isYours":true,"otherName":"{{other}}","total":1234.5,"placedAtUtc":"2026-12-20T10:00:00+00:00","status":"{{status}}","invoiceStatus":"Overdue","dueOn":"2026-12-21","isDisputed":false}""";

    [Theory]
    [InlineData(EmptyCommerceJson, "Search local sharing by town or village")]
    [InlineData("""{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Wholesaler"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":null}""", "Search products, orders and customers")]
    [InlineData("""{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Retailer"],"defaultRole":"Retailer","needsBusinessProfile":true,"business":null}""", "Search wholesale products and suppliers")]
    [InlineData("""{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}""", "Search products, buying groups and local sharing")]
    [InlineData("""{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}""", "Search wholesalers, retailers and locations")]
    public async Task Should_AdaptGlobalSearchPlaceholderToActiveRole(string commerceJson, string expectedPlaceholder)
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, commerceJson) }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");

        Assert.Contains($"placeholder=\"{expectedPlaceholder}\"", home);
    }

    [Fact]
    public async Task Should_ShowRecentNotificationsInDropdown()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, EmptyCommerceJson),
                ["/api/v1/alerts/unseen"] = (HttpStatusCode.OK, """{"count":1,"recent":[{"id":"44444444-4444-4444-4444-444444444440","kind":"RequestReceived","subjectId":"33333333-3333-3333-3333-333333333333","title":"Ladder","actorName":"Bobby","createdAtUtc":"2026-07-01T10:00:00+00:00","isSeen":false}]}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string home = await client.GetStringAsync("/");

        Assert.Contains("Bobby asked for your listing: Ladder", home);
        Assert.Contains("href=\"/requests/33333333-3333-3333-3333-333333333333\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/Activity\">See all</a>", home);
    }

    [Fact]
    public async Task Should_PrioritiseOneActionAndKeepGroupDiscoveryAndTheFourCustomerLinks()
    {
        const string urgent = "77777777-7777-7777-7777-777777777777";
        const string suggestion = "66666666-6666-6666-6666-666666666666";
        string order = OrderJson("Glen Farm", "Dispatched");
        string dashboard = $$"""
            {
              "purchases":{"pendingCount":1,"pending":[{"task":"Confirm","order":{{order}} }],"onItsWay":{{order}} },
              "orderCount":1,"categories":[],"picks":[],"retailers":[],
              "buyingGroups":{
                "pendingCount":2,"pending":[
                  {"id":"{{urgent}}","name":"Flour club","action":"Pay","dueOn":"2027-01-03"},
                  {"id":"44444444-4444-4444-4444-444444444444","name":"Market box","action":"Vote"}],
                "suggested":[{"id":"{{suggestion}}","name":"Green veg","scope":"Cork","focus":"Vegetables",
                  "targetSize":4,"memberCount":2,"deadline":"2027-01-20","status":"Forming"}]
              }
            }
            """;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                ["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK, dashboard)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string home = await client.GetStringAsync("/");
        Assert.Contains("Pay for your order with Flour club", home);
        Assert.Contains($"/buying-groups/{urgent}", home);
        Assert.Contains("Due 3 Jan 2027", home);
        Assert.Contains("+2 more pending", home);
        Assert.Contains("Vote on offers for Market box", home);
        Assert.DoesNotContain("Follow this order", home);
        Assert.Contains("Green veg", home);
        Assert.Contains($"/buying-groups/{suggestion}", home);
        Assert.True(home.IndexOf("Green veg", StringComparison.Ordinal) < home.IndexOf("Browse by category", StringComparison.Ordinal));
        string rail = Regex.Match(home, "<aside class=\"side-rail\">.*?</aside>", RegexOptions.Singleline).Value;
        foreach (string label in new[] { "Browse", "Buying groups", "My orders", "Local sharing" })
            Assert.Contains(label, rail);
        Assert.DoesNotContain("Cart", rail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ShowGroupBeforeJoiningAndReserveUpdatesForMembers(bool winsLastPlace)
    {
        const string id = "33333333-3333-3333-3333-333333333333";
        const string link = "/buying-groups/" + id;
        const string endpoint = "/api/v1" + link;
        static string Details(bool open, bool member) => JsonSerializer.Serialize(new
        {
            group = new
            {
                id, name = "Food club", focus = "Carrots", scope = "Cork", targetSize = 3,
                memberCount = open ? 2 : 3, deadline = "2027-01-20", isMember = member,
                status = open ? "Forming" : "Negotiating"
            },
            open, preferredProducts = Array.Empty<Guid>()
        });
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, Details(true, false)),
                [endpoint + "/join"] = (winsLastPlace ? HttpStatusCode.NoContent : HttpStatusCode.Conflict, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string preview = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        foreach (string text in new[] { "Carrots", "Cork", "2 of 3 members", "20 Jan 2027", "Join buying group" })
            Assert.Contains(text, preview);
        Assert.DoesNotContain("Group updates", preview);
        using var joined = await SendFormAsync(client, cookies, link + "?handler=Join", new()
        {
            ["__RequestVerificationToken"] = ExtractToken(preview)
        });
        Assert.Equal(HttpStatusCode.Redirect, joined.StatusCode);
        api.Responses[endpoint] = (HttpStatusCode.OK, Details(false, winsLastPlace));
        string result = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, joined.Headers.Location!.OriginalString);
        Assert.Contains("3 of 3 members", result);
        Assert.DoesNotContain("Join buying group", result);
        Assert.Contains("no longer accepting new members", result);
        if (winsLastPlace)
        {
            Assert.Contains("You joined the group.", result);
            Assert.Contains("Group updates", result);
            Assert.Contains("Negotiations are underway", result);
        }
        else
            Assert.DoesNotContain("Group updates", result);
    }

    [Fact]
    public async Task Should_RenderGroupMessagesSafelyAndKeepArchivedHistory()
    {
        const string id = "33333333-3333-3333-3333-333333333333";
        const string link = "/buying-groups/" + id;
        const string endpoint = "/api/v1" + link;
        const string detail = """
            {"group":{"id":"33333333-3333-3333-3333-333333333333","name":"Food club","isMember":true,
              "status":"Negotiating"},"open":false,"preferredProducts":[],
             "feed":{"olderThan":12,"posts":[
               {"text":"Target reached","sentAtUtc":"2026-07-01T12:00:00Z","isSystem":true},
               {"text":"<script>hello</script>","sentAtUtc":"2026-07-01T11:00:00Z","isOrganiser":true,
                "author":{"firstName":"Sam","memberSince":"2026-04-02"}}]}}
            """;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, detail),
                [endpoint + "/messages"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        foreach (string text in new[] { "Group Organiser", "Sam", "Member since 2 April 2026", "Target reached",
                     "&lt;script&gt;hello&lt;/script&gt;", "before=12#messages", "Post message" })
            Assert.Contains(text, html);
        Assert.DoesNotContain("<script>hello", html);
        Task<HttpResponseMessage> Post(string message) => SendFormAsync(client, cookies, link + "?handler=Message", new()
        {
            ["Message"] = message, ["__RequestVerificationToken"] = ExtractToken(html)
        });
        using var empty = await Post(" ");
        Assert.Contains("Enter a message", await empty.Content.ReadAsStringAsync());
        using var posted = await Post("Hello");
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.Equal(link + "#messages", posted.Headers.Location?.OriginalString);
        api.Responses[endpoint] = (HttpStatusCode.OK, detail.Replace("Negotiating", "Expired", StringComparison.Ordinal));
        api.Responses[endpoint + "/messages"] = (HttpStatusCode.Conflict, "");
        using var closed = await Post("Too late");
        string archived = await closed.Content.ReadAsStringAsync();
        Assert.Contains("Your message was not posted", archived);
        Assert.Contains("Target reached", archived);
        Assert.DoesNotContain("Post message", archived);
    }

    [Fact]
    public async Task Should_RequireEarlyTriggerConfirmation_ForOrganiserOnly()
    {
        const string id = "33333333-3333-3333-3333-333333333333";
        const string link = "/buying-groups/" + id;
        const string endpoint = "/api/v1" + link;
        static string Details(bool organiser) => JsonSerializer.Serialize(new
        {
            group = new
            {
                id, name = "Early club", focus = "Carrots", scope = "Cork", targetSize = 4,
                memberCount = 2, deadline = "2027-01-20", isMember = true, isOrganiser = organiser,
                status = "Forming"
            },
            open = true, preferredProducts = Array.Empty<Guid>()
        });
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, Details(true)),
                [endpoint + "/bulk-request"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string organiserHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        Assert.Contains("Start negotiations early", organiserHtml);
        Assert.Contains("reduced negotiating power", organiserHtml);

        using var uncheckedPost = await SendFormAsync(client, cookies, link + "?handler=TriggerEarly", new()
        {
            ["__RequestVerificationToken"] = ExtractToken(organiserHtml)
        });
        string uncheckedHtml = await uncheckedPost.Content.ReadAsStringAsync();
        Assert.Contains("Confirm that you understand starting early reduces negotiating power.", uncheckedHtml);

        using var confirmedPost = await SendFormAsync(client, cookies, link + "?handler=TriggerEarly", new()
        {
            ["ConfirmEarlyTrigger"] = "true",
            ["EarlyTargetPrice"] = "6.50",
            ["__RequestVerificationToken"] = ExtractToken(uncheckedHtml)
        });
        Assert.Equal(HttpStatusCode.Redirect, confirmedPost.StatusCode);
        Assert.Equal(link + "#bulk-request", confirmedPost.Headers.Location?.OriginalString);

        api.Responses[endpoint] = (HttpStatusCode.OK, Details(false));
        string memberHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        Assert.DoesNotContain("Start negotiations early", memberHtml);
    }

    [Fact]
    public async Task Should_RenderBulkPurchaseRequestAndNoOffersRecoveryActions()
    {
        const string id = "33333333-3333-3333-3333-333333333333";
        const string link = "/buying-groups/" + id;
        const string endpoint = "/api/v1" + link;
        const string detail = """
            {"group":{"id":"33333333-3333-3333-3333-333333333333","name":"Food club","focus":"Carrots",
              "scope":"Cork","targetSize":2,"memberCount":2,"deadline":"2027-01-20","isMember":true,
              "isOrganiser":true,"status":"Negotiating","targetPrice":6.50},
             "open":false,"preferredProducts":[],
             "bulkRequest":{"id":"44444444-4444-4444-4444-444444444444","combinedQuantity":5,"memberCount":2,
              "scope":"Cork","targetPrice":6.50,"sentAtUtc":"2027-01-01T10:00:00Z","responseDeadline":"2027-01-08",
              "round":1,"noOffersPrompted":true,"targetedSellerCount":2,"pendingSellerCount":0,
              "respondedSellerCount":0,"declinedSellerCount":0,"noResponseSellerCount":2}}
            """;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, detail),
                [endpoint + "/bulk-request/reopen"] = (HttpStatusCode.NoContent, ""),
                [endpoint + "/dissolve"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        foreach (string text in new[] { "Bulk purchase request", "5 units", "6.50", "8 Jan 2027", "No Response",
                     "No seller offers received.", "Extend deadline", "Adjust target price", "Dissolve group" })
            Assert.Contains(text, html);

        string token = ExtractToken(html);
        using var extended = await SendFormAsync(client, cookies, link + "?handler=ExtendDeadline", new()
        {
            ["ExtendDays"] = "10", ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, extended.StatusCode);

        using var adjusted = await SendFormAsync(client, cookies, link + "?handler=AdjustTargetPrice", new()
        {
            ["AdjustedTargetPrice"] = "7.00", ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, adjusted.StatusCode);

        using var dissolved = await SendFormAsync(client, cookies, link + "?handler=Dissolve", new()
        {
            ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, dissolved.StatusCode);
    }

    [Fact]
    public async Task Should_RenderSellerGroupRequestsAndComparisonTable()
    {
        const string requestId = "55555555-5555-5555-5555-555555555555";
        const string groupId = "33333333-3333-3333-3333-333333333333";
        const string requestsJson = $$"""
            {"items":[{"requestId":"{{requestId}}","groupId":"{{groupId}}","groupName":"Carrot co-op","focus":"Carrots",
              "categoryId":"22222222-2222-2222-2222-222222222222","productId":null,"combinedQuantity":15,"memberCount":3,
              "scope":"Cork","targetPrice":7.50,"responseDeadline":"2027-01-08","sentAtUtc":"2027-01-01T10:00:00Z",
              "status":"Pending","currentInventory":40,"canRespond":true,"offer":null}]}
            """;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/catalogue/me/group-requests"] = (HttpStatusCode.OK, requestsJson),
                [$"/api/v1/catalogue/me/group-requests/{requestId}/offer"] = (HttpStatusCode.OK, $$"""
                    {"id":"66666666-6666-6666-6666-666666666666","unitPrice":7.00,"minQuantity":10,"maxQuantity":20,
                     "deliveryTimeline":"3 days","expiryDate":"2027-01-15","notes":"Fresh harvest","revision":1,
                     "submittedAtUtc":"2027-01-01T10:05:00Z","updatedAtUtc":"2027-01-01T10:05:00Z"}
                    """),
                [$"/api/v1/catalogue/me/group-requests/{requestId}/decline"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/products/group-requests");
        foreach (string text in new[] { "Carrot co-op", "40", "7.50", "8 Jan 2027", "Submit offer", "Decline request" })
            Assert.Contains(text, html);

        string token = ExtractToken(html);
        using var offerResp = await SendFormAsync(client, cookies, "/products/group-requests?handler=Offer", new()
        {
            ["RequestId"] = requestId, ["UnitPrice"] = "7.00", ["MinQuantity"] = "10", ["MaxQuantity"] = "20",
            ["DeliveryTimeline"] = "3 days", ["ExpiryDate"] = "2027-01-15", ["Notes"] = "Fresh harvest",
            ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, offerResp.StatusCode);

        using var declineResp = await SendFormAsync(client, cookies, "/products/group-requests?handler=Decline", new()
        {
            ["RequestId"] = requestId, ["Reason"] = "Out of season", ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, declineResp.StatusCode);

        using var groupApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [$"/api/v1/buying-groups/{groupId}"] = (HttpStatusCode.OK, $$"""
                    {"group":{"id":"{{groupId}}","name":"Carrot co-op","focus":"Carrots","scope":"Cork","targetSize":3,
                      "memberCount":3,"deadline":"2027-01-20","isMember":true,"isOrganiser":false,"status":"Negotiating","targetPrice":7.50},
                     "open":false,"preferredProducts":[],
                     "bulkRequest":{"id":"{{requestId}}","combinedQuantity":15,"memberCount":3,"scope":"Cork","targetPrice":7.50,
                      "sentAtUtc":"2027-01-01T10:00:00Z","responseDeadline":"2027-01-08","round":1,"noOffersPrompted":false,
                      "targetedSellerCount":1,"pendingSellerCount":0,"respondedSellerCount":1,"declinedSellerCount":0,"noResponseSellerCount":0},
                     "offers":[{"id":"66666666-6666-6666-6666-666666666666","businessId":"11111111-1111-1111-1111-111111111111",
                      "sellerName":"Emerald Growers","sellerRole":"Wholesaler","unitPrice":7.00,"minQuantity":10,"maxQuantity":20,
                      "deliveryTimeline":"3 days","expiryDate":"2027-01-15","notes":"Fresh harvest","revision":2,
                      "updatedAtUtc":"2027-01-01T10:05:00Z","meetsTargetPrice":true}]}
                    """)
            }
        };
        await using var groupFactory = CreateFactory(groupApi);
        using var groupClient = CreateClient(groupFactory, Alice);
        string groupHtml = await groupClient.GetStringAsync($"/buying-groups/{groupId}");
        foreach (string text in new[] { "Seller offers", "Emerald Growers", "rev 2", "7.00", "10–20", "3 days", "Meets target", "Fresh harvest" })
            Assert.Contains(text, groupHtml);
    }

    [Fact]
    public async Task Should_RenderLifecycleControlsExpiryRestartAndSupportNotice()
    {
        const string groupId = "33333333-3333-3333-3333-333333333333";
        const string categoryId = "22222222-2222-2222-2222-222222222222";
        const string link = "/buying-groups/" + groupId;
        const string endpoint = "/api/v1" + link;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, $$"""
                    {"group":{"id":"{{groupId}}","name":"Veg club","focus":"Food","categoryId":"{{categoryId}}",
                      "scope":"Cork","targetSize":4,"memberCount":1,"deadline":"2027-01-20","isMember":true,
                      "isOrganiser":true,"status":"Forming","targetPrice":5.25},"open":true,"invitationActive":true,"preferredProducts":[]}
                    """),
                [endpoint + "/dissolve"] = (HttpStatusCode.NoContent, ""),
                ["/api/v1/catalogue/products"] = (HttpStatusCode.OK, $$"""
                    {"products":[],"total":0,"hasMore":false,"counties":["Cork"],
                     "categories":[{"id":"{{categoryId}}","name":"Food","path":"Food","count":1}]}
                    """),
                ["/api/v1/alerts"] = (HttpStatusCode.OK, $$"""
                    {"urgent":[],"hasMore":false,"alerts":[{"id":"77777777-7777-7777-7777-777777777777",
                      "kind":"BuyingGroupExpired","subjectId":"{{groupId}}","title":"Veg club",
                      "actorName":null,"createdAtUtc":"2027-01-01T10:00:00Z","isSeen":false}]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        // Forming organiser sees voluntary dissolve action.
        string forming = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        Assert.Contains("Dissolve group", forming);
        using var dissolved = await SendFormAsync(client, cookies, link + "?handler=Dissolve", new()
        {
            ["__RequestVerificationToken"] = ExtractToken(forming)
        });
        Assert.Equal(HttpStatusCode.Redirect, dissolved.StatusCode);

        // Activity page includes one-click restart link for expired buying groups.
        string activity = await client.GetStringAsync("/Activity");
        Assert.Contains("Start a new group with the same settings", activity);
        Assert.Contains($"/buying-groups/new?from={groupId}", activity, StringComparison.OrdinalIgnoreCase);

        // Pre-populated create form from expired group.
        string prefilled = await client.GetStringAsync($"/buying-groups/new?from={groupId}");
        Assert.Contains("Veg club", prefilled);
        Assert.Contains("5.25", prefilled);

        // Negotiating organiser sees platform support notice instead of self-service dissolve.
        api.Responses[endpoint] = (HttpStatusCode.OK, $$"""
            {"group":{"id":"{{groupId}}","name":"Veg club","focus":"Food","categoryId":"{{categoryId}}",
              "scope":"Cork","targetSize":4,"memberCount":4,"deadline":"2027-01-20","isMember":true,
              "isOrganiser":true,"status":"Negotiating"},"open":false,"invitationActive":false,
              "supportEmail":"support@coop-market.example","preferredProducts":[]}
            """);
        string negotiating = await client.GetStringAsync(link);
        Assert.Contains("Self-service dissolution is unavailable", negotiating);
        Assert.Contains("support@coop-market.example", negotiating);
        Assert.DoesNotContain("Dissolve group", negotiating);

        // Deactivated invitation message for non-members on expired groups.
        api.Responses[endpoint] = (HttpStatusCode.OK, $$"""
            {"group":{"id":"{{groupId}}","name":"Veg club","focus":"Food","categoryId":"{{categoryId}}",
              "scope":"Cork","targetSize":4,"memberCount":1,"deadline":"2026-12-20","isMember":false,
              "isOrganiser":false,"status":"Expired","isArchived":true},"open":false,"invitationActive":false,"preferredProducts":[]}
            """);
        string expired = await client.GetStringAsync(link);
        Assert.Contains("This invitation link is no longer active.", expired);
        Assert.Contains("Archived", expired);
    }

    [Fact]
    public async Task Should_RenderSuggestedGroupReasonsDismissAndInitiationPrompt()
    {
        const string groupId = "33333333-3333-3333-3333-333333333333";
        const string categoryId = "22222222-2222-2222-2222-222222222222";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                ["/api/v1/orders/customer-dashboard"] = (HttpStatusCode.OK, $$"""
                    {"purchases":{"pendingCount":0,"pending":[],"onItsWay":null},"orderCount":0,"county":"Cork",
                     "categories":[],"picks":[],"retailers":[],
                     "buyingGroups":{"pendingCount":0,"pending":[],
                       "suggested":[{"id":"{{groupId}}","name":"Green veg","focus":"Food","categoryId":"{{categoryId}}",
                         "targetSize":4,"memberCount":1,"scope":"Cork","deadline":"2027-01-20","status":"Forming",
                         "isOrganiser":false,"isMember":false,"matchReason":"Based on your browsing in Food in Co. Cork."}],
                       "initiationPrompt":{"categoryId":"{{categoryId}}","categoryName":"Bakery","scope":"Cork",
                         "interestedBuyers":2,"reason":"You and 1 other buyer in Co. Cork have been browsing Bakery."} } }
                    """),
                [$"/api/v1/buying-groups/{groupId}/dismiss"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        string home = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        Assert.Contains("Based on your browsing in Food in Co. Cork.", home);
        Assert.Contains("Dismiss", home);
        Assert.Contains("You and 1 other buyer in Co. Cork have been browsing Bakery.", home);
        Assert.Contains("Start a buying group for Bakery", home);
        Assert.Contains($"categoryId={categoryId}", home, StringComparison.OrdinalIgnoreCase);

        using var dismissed = await SendFormAsync(client, cookies, "/buying-groups?handler=Dismiss", new()
        {
            ["id"] = groupId, ["returnUrl"] = "/", ["__RequestVerificationToken"] = ExtractToken(home)
        });
        Assert.Equal(HttpStatusCode.Redirect, dismissed.StatusCode);
        Assert.Equal("/", dismissed.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_RenderOfferVotingAndSingleOfferReviewControls()
    {
        const string groupId = "33333333-3333-3333-3333-333333333333";
        const string offerId = "66666666-6666-6666-6666-666666666666";
        const string link = "/buying-groups/" + groupId;
        const string endpoint = "/api/v1" + link;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, $$"""
                    {"group":{"id":"{{groupId}}","name":"Vote club","focus":"Carrots","scope":"Cork","targetSize":2,
                      "memberCount":2,"deadline":"2027-01-20","isMember":true,"isOrganiser":true,"status":"Negotiating"},
                     "open":false,"preferredProducts":[],
                     "bulkRequest":{"id":"55555555-5555-5555-5555-555555555555","combinedQuantity":6,"memberCount":2,
                      "scope":"Cork","targetPrice":8.00,"sentAtUtc":"2027-01-01T10:00:00Z","responseDeadline":"2027-01-08",
                      "round":1,"noOffersPrompted":false,"targetedSellerCount":2,"pendingSellerCount":0,
                      "respondedSellerCount":2,"declinedSellerCount":0,"noResponseSellerCount":0},
                     "offers":[{"id":"{{offerId}}","businessId":"11111111-1111-1111-1111-111111111111",
                      "sellerName":"Emerald Growers","sellerRole":"Wholesaler","unitPrice":7.50,"minQuantity":2,"maxQuantity":20,
                      "deliveryTimeline":"2 days","expiryDate":"2027-01-15","notes":"Fresh","revision":1,
                      "updatedAtUtc":"2027-01-01T10:05:00Z","meetsTargetPrice":true,"sellerRating":4.8,"sellerRatingCount":5,
                      "estimatedIndividualCost":22.50,"voteCount":1,"isWinningOffer":false}],
                     "voting":{"votingOpen":true,"isSingleOfferReview":false,"votingClosesAtUtc":"2027-01-04T10:00:00Z",
                      "winningOfferId":null,"myVoteOfferId":null,"myVoteAccepted":null,
                      "tieBreakerRule":"Ties are automatically broken in favour of the offer with the lowest unit price.",
                      "canOpenVotingEarly":false} }
                    """),
                [endpoint + "/vote"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        foreach (string text in new[] { "4.8/5 (5)", "22.50", "lowest unit price", "Votes", "Vote" })
            Assert.Contains(text, html);

        using var voteResp = await SendFormAsync(client, cookies, link + "?handler=Vote", new()
        {
            ["offerId"] = offerId, ["__RequestVerificationToken"] = ExtractToken(html)
        });
        Assert.Equal(HttpStatusCode.Redirect, voteResp.StatusCode);
    }

    [Fact]
    public async Task Should_RenderCommitmentFormAndMoqShortfallControls()
    {
        const string groupId = "33333333-3333-3333-3333-333333333333";
        const string link = "/buying-groups/" + groupId;
        const string endpoint = "/api/v1" + link;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, $$"""
                    {"group":{"id":"{{groupId}}","name":"Commit club","focus":"Carrots","scope":"Cork","targetSize":2,
                      "memberCount":2,"deadline":"2027-01-20","isMember":true,"isOrganiser":true,"status":"Committed"},
                     "open":false,"preferredProducts":[],
                     "commitment":{"status":"Pending","quantity":3,"unitPrice":6.00,"totalAmount":18.00,
                      "offerMinQuantity":5,"offerMaxQuantity":20,"committedTotalQuantity":3,"confirmedCount":1,
                      "pendingCount":1,"excludedCount":0,"deadlineUtc":"2027-01-06T10:00:00Z","windowOpen":true,
                      "moqShortfallDetected":true,"sellerShortfallDecision":"None","groupShortfallDecision":"None"} }
                    """),
                [endpoint + "/commit"] = (HttpStatusCode.NoContent, ""),
                [endpoint + "/shortfall-decision"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        foreach (string text in new[] { "Your individual commitment", "18.00", "Confirm binding commitment",
                     "MOQ shortfall detected.", "Request lower volume", "Renegotiate terms", "Withdraw without penalty" })
            Assert.Contains(text, html);

        string token = ExtractToken(html);
        using var committed = await SendFormAsync(client, cookies, link + "?handler=Commit", new()
        {
            ["CommitQuantity"] = "3", ["RecipientName"] = "Alice", ["Phone"] = "021 555 0100",
            ["AddressLine1"] = "1 Main St", ["Town"] = "Cobh", ["County"] = "Cork",
            ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, committed.StatusCode);

        using var decision = await SendFormAsync(client, cookies, link + "?handler=ShortfallDecision", new()
        {
            ["decision"] = "Renegotiate", ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, decision.StatusCode);
    }

    [Fact]
    public async Task Should_RenderGroupOrderFulfilmentAndDisputeControls()
    {
        const string groupId = "33333333-3333-3333-3333-333333333333";
        const string orderId = "88888888-8888-8888-8888-888888888888";
        const string link = "/buying-groups/" + groupId;
        const string endpoint = "/api/v1" + link;
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [endpoint] = (HttpStatusCode.OK, $$"""
                    {"group":{"id":"{{groupId}}","name":"Fulfil club","focus":"Carrots","scope":"Cork","targetSize":2,
                      "memberCount":2,"deadline":"2027-01-20","isMember":true,"isOrganiser":false,"status":"Fulfilled"},
                     "open":false,"preferredProducts":[],
                     "groupOrder":{"id":"{{orderId}}","status":"Delivered","quantity":3,"unitPrice":6.00,"totalAmount":18.00,
                      "paymentInvoiceReference":"GP-123456","estimatedDeliveryDate":"2027-01-12","trackingReference":"TRK-42",
                      "dispatchedAtUtc":"2027-01-10T10:00:00Z","deliveredAtUtc":"2027-01-12T10:00:00Z",
                      "completedAtUtc":null,"receiptConfirmedAtUtc":null,"disputeWindowEndsOn":"2027-01-26",
                      "canConfirmReceipt":true,"canRaiseDispute":true,"disputeReason":null,"disputeNotes":null,"disputedAtUtc":null} }
                    """),
                [endpoint + "/order/confirm-receipt"] = (HttpStatusCode.NoContent, ""),
                [endpoint + "/order/dispute"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        foreach (string text in new[] { "Your group order portion", "TRK-42", "Confirm receipt", "Raise dispute" })
            Assert.Contains(text, html);

        string token = ExtractToken(html);
        using var confirmResp = await SendFormAsync(client, cookies, link + "?handler=ConfirmReceipt", new()
        {
            ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, confirmResp.StatusCode);

        using var disputeResp = await SendFormAsync(client, cookies, link + "?handler=RaiseDispute", new()
        {
            ["DisputeReason"] = "Damaged", ["DisputeNotes"] = "Box torn", ["__RequestVerificationToken"] = token
        });
        Assert.Equal(HttpStatusCode.Redirect, disputeResp.StatusCode);

        using var sellerApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/catalogue/me/group-requests"] = (HttpStatusCode.OK, """{"items":[]}"""),
                ["/api/v1/catalogue/me/group-orders"] = (HttpStatusCode.OK, $$"""
                    {"items":[{"id":"{{orderId}}","groupId":"{{groupId}}","groupName":"Fulfil club","status":"Processing",
                      "totalQuantity":5,"unitPrice":6.00,"totalAmount":30.00,"createdAtUtc":"2027-01-09T10:00:00Z",
                      "processingAtUtc":"2027-01-09T12:00:00Z","dispatchedAtUtc":null,"deliveredAtUtc":null,
                      "completedAtUtc":null,"disputeWindowEndsOn":null,
                      "manifests":[{"id":"99999999-9999-9999-9999-999999999999","memberId":"11111111-1111-1111-1111-111111111111",
                        "quantity":5,"totalAmount":30.00,"recipientName":"Bob Byrne","phone":"021 555 0100",
                        "addressLine1":"1 Main St","addressLine2":null,"town":"Cobh","county":"Cork","postcode":"P24 AB12",
                        "paymentInvoiceReference":"GP-123456","estimatedDeliveryDate":null,"trackingReference":null,
                        "dispatchedAtUtc":null,"receiptConfirmedAtUtc":null,"disputeReason":null,"disputeNotes":null,"disputedAtUtc":null}]}]}
                    """),
                [$"/api/v1/catalogue/me/group-orders/{orderId}/status"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var sellerFactory = CreateFactory(sellerApi);
        using var sellerClient = CreateClient(sellerFactory, Alice);
        var sellerCookies = new CookieContainer();
        string sellerHtml = await SendWithCookiesAsync(sellerClient, sellerCookies, HttpMethod.Get, "/products/group-requests");
        foreach (string text in new[] { "Consolidated group orders", "Bob Byrne", "Mark Dispatched" })
            Assert.Contains(text, sellerHtml);
    }

    [Fact]
    public async Task Should_RenderGroupPurchaseInvoiceBadgesAndConsolidatedSellerView()
    {
        const string groupOrderId = "44444444-4444-4444-4444-444444444444";
        const string bobOrderId = "55555555-5555-5555-5555-555555555555";
        const string aliceOrderId = "66666666-6666-6666-6666-666666666666";

        using var buyerApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                ["/api/v1/orders"] = (HttpStatusCode.OK, $$"""
                    {"orders":[{"id":"{{bobOrderId}}","number":10001,"isYours":true,"otherName":"Emerald Growers",
                      "total":19.50,"placedAtUtc":"2027-01-01T10:00:00Z","status":"Placed","invoiceStatus":"Unpaid",
                      "dueOn":"2027-01-15","isDisputed":false,"isGroupPurchase":true,
                      "groupOrderId":"{{groupOrderId}}","groupName":"Invoice club"}],
                     "hasMore":false,"invoiceCounts":[]}
                    """)
            }
        };
        await using var buyerFactory = CreateFactory(buyerApi);
        using var buyerClient = CreateClient(buyerFactory, Alice);
        string buyerHtml = await buyerClient.GetStringAsync("/orders");
        Assert.Contains("Group Purchase", buyerHtml);
        Assert.Contains("Invoice club", buyerHtml);

        using var sellerApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/orders"] = (HttpStatusCode.OK, $$"""
                    {"orders":[],"hasMore":false,"invoiceCounts":[],
                     "groupOrders":[{"groupOrderId":"{{groupOrderId}}","groupName":"Invoice club",
                      "placedAtUtc":"2027-01-01T10:00:00Z","totalQuantity":5,"totalValue":32.50,"invoiceCount":2,
                      "memberInvoices":[
                        {"orderId":"{{bobOrderId}}","orderNumber":10001,"invoiceNumber":1,"buyerName":"Bob Byrne",
                         "quantity":3,"total":19.50,"invoiceStatus":"Unpaid","dueOn":"2027-01-15","balance":19.50},
                        {"orderId":"{{aliceOrderId}}","orderNumber":10002,"invoiceNumber":2,"buyerName":"Alice O'Neill",
                         "quantity":2,"total":13.00,"invoiceStatus":"Paid","dueOn":"2027-01-15","balance":0.00}
                      ]}]}
                    """)
            }
        };
        await using var sellerFactory = CreateFactory(sellerApi);
        using var sellerClient = CreateClient(sellerFactory, Alice);
        string sellerHtml = await sellerClient.GetStringAsync("/orders/received");
        foreach (string text in new[] { "Group purchase orders", "View Member Invoices", "2 member invoices", "32.50", "INV-000001", "INV-000002" })
            Assert.Contains(text, sellerHtml);
        Assert.DoesNotContain("mark all paid", sellerHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_RenderSalespersonMeetingRequestComposerAndConflictWarning()
    {
        const string wholesalerId = "11111111-1111-1111-1111-111111111111";
        const string retailerId = "22222222-2222-2222-2222-222222222222";
        const string productId = "33333333-3333-3333-3333-333333333333";

        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/meetings"] = (HttpStatusCode.OK, $$"""
                    {"items":[],"hasActiveAffiliation":true,
                     "affiliatedWholesalers":[{"businessId":"{{wholesalerId}}","name":"Emerald Growers","place":"Cork"}]}
                    """),
                ["/api/v1/meetings/retailers"] = (HttpStatusCode.OK, $$"""
                    {"items":[{"businessId":"{{retailerId}}","name":"Cobh Corner Shop","place":"Cobh"}]}
                    """),
                ["/api/v1/meetings/wholesaler-products"] = (HttpStatusCode.OK, $$"""
                    {"items":[{"id":"{{productId}}","name":"Organic Apples","imageId":null,"retailerUnitPrice":10.00,"isAvailable":true}]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/meetings");
        foreach (string text in new[] { "Send a meeting request", "Emerald Growers", "Cobh Corner Shop", "Organic Apples" })
            Assert.Contains(text, html);
    }

    [Fact]
    public async Task Should_RenderRetailerMeetingRequestsWithThumbnailsAndActions()
    {
        const string meetingId = "77777777-7777-7777-7777-777777777777";
        const string productId = "88888888-8888-8888-8888-888888888888";
        const string imageId = "99999999-9999-9999-9999-999999999999";

        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Retailer", StringComparison.Ordinal)),
                ["/api/v1/meetings"] = (HttpStatusCode.OK, $$"""
                    {"items":[{"id":"{{meetingId}}","salespersonMemberId":"11111111-1111-1111-1111-111111111111",
                      "salespersonName":"Sam Rep","wholesalerBusinessId":"22222222-2222-2222-2222-222222222222",
                      "wholesalerName":"Emerald Growers","retailerBusinessId":"33333333-3333-3333-3333-333333333333",
                      "retailerName":"Cobh Corner Shop","retailerPlace":"Cobh",
                      "proposedStartUtc":"2027-01-10T10:00:00Z","durationMinutes":30,"locationType":"InPerson",
                      "agenda":"Spring catalogue preview","status":"Pending","rescheduleRoundCount":0,
                      "proposedByOther":true,"cancelReason":null,"declineReason":null,"createdAtUtc":"2027-01-01T10:00:00Z",
                      "productReferences":[{"productId":"{{productId}}","name":"Organic Apples","imageId":"{{imageId}}","retailerUnitPrice":10.00,"isAvailable":false}]}],
                     "hasActiveAffiliation":false,"affiliatedWholesalers":[]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync("/meetings");
        foreach (string text in new[] { "Pending meeting requests", "Sam Rep", "Emerald Growers", "Organic Apples", "Currently Unavailable", "Accept", "Decline", "Propose alternative time", $"/catalogue/images/{imageId}" })
            Assert.Contains(text, html);
    }

    [Fact]
    public async Task Should_SurfacePendingMeetingRequestsInRetailerDashboardTopZone()
    {
        const string meetingId = "77777777-7777-7777-7777-777777777777";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Retailer", StringComparison.Ordinal)),
                ["/api/v1/orders/purchases"] = (HttpStatusCode.OK, """{"pendingCount":0,"pending":[],"onItsWay":null}"""),
                ["/api/v1/orders/suggested-wholesalers"] = (HttpStatusCode.OK, """{"county":"Cork","wholesalers":[]}"""),
                ["/api/v1/meetings"] = (HttpStatusCode.OK, $$"""
                    {"items":[
                      {"id":"{{meetingId}}","salespersonMemberId":"11111111-1111-1111-1111-111111111111",
                       "salespersonName":"Sam Rep","wholesalerBusinessId":"22222222-2222-2222-2222-222222222222",
                       "wholesalerName":"Emerald Growers","retailerBusinessId":"33333333-3333-3333-3333-333333333333",
                       "retailerName":"Cobh Corner Shop","retailerPlace":"Cobh",
                       "proposedStartUtc":"2027-01-10T10:00:00Z","durationMinutes":30,"locationType":"InPerson",
                       "agenda":"Spring intro","status":"Pending","rescheduleRoundCount":0,
                       "proposedByOther":true,"cancelReason":null,"declineReason":null,"createdAtUtc":"2027-01-01T10:00:00Z",
                       "productReferences":[]},
                      {"id":"66666666-6666-6666-6666-666666666666","salespersonMemberId":"11111111-1111-1111-1111-111111111111",
                       "salespersonName":"Pat Rep","wholesalerBusinessId":"22222222-2222-2222-2222-222222222222",
                       "wholesalerName":"Munster Foods","retailerBusinessId":"33333333-3333-3333-3333-333333333333",
                       "retailerName":"Cobh Corner Shop","retailerPlace":"Cobh",
                       "proposedStartUtc":"2027-01-11T10:00:00Z","durationMinutes":45,"locationType":"Virtual",
                       "agenda":"Summer lines","status":"Pending","rescheduleRoundCount":0,
                       "proposedByOther":true,"cancelReason":null,"declineReason":null,"createdAtUtc":"2027-01-01T10:00:00Z",
                       "productReferences":[]}
                    ],"hasActiveAffiliation":false,"affiliatedWholesalers":[]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync("/");
        Assert.Contains("Needs you now", html);
        Assert.Contains("Meeting request from Sam Rep (Emerald Growers)", html);
        Assert.Contains("+1 more pending", html);
        Assert.Contains("Pat Rep", html);
    }

    [Fact]
    public async Task Should_RenderSalespersonCalendarWeekMonthTerritoryGroupsAndBlockedTime()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/meetings/calendar"] = (HttpStatusCode.OK, """
                    {"view":"week","anchorDate":"2027-01-04","startDate":"2027-01-04","endDate":"2027-01-10",
                     "regionFilter":null,"availableRegions":["Cork","Dublin"],
                     "meetings":[
                       {"id":"11111111-1111-1111-1111-111111111111","wholesalerBusinessId":"22222222-2222-2222-2222-222222222222",
                        "wholesalerName":"Emerald Growers","retailerBusinessId":"33333333-3333-3333-3333-333333333333",
                        "retailerName":"Cobh Shop","retailerPlace":"Cobh, Co. Cork","region":"Cork","retailerColorIndex":1,
                        "proposedStartUtc":"2027-01-05T10:00:00Z","durationMinutes":30,"locationType":"InPerson",
                        "agenda":"Pitch 1","status":"Confirmed","proposedByOther":false,"hasScheduleConflict":false,
                        "isTerritoryGroup":true,"day":"2027-01-05"},
                       {"id":"44444444-4444-4444-4444-444444444444","wholesalerBusinessId":"22222222-2222-2222-2222-222222222222",
                        "wholesalerName":"Emerald Growers","retailerBusinessId":"55555555-5555-5555-5555-555555555555",
                        "retailerName":"Midleton Mart","retailerPlace":"Midleton, Co. Cork","region":"Cork","retailerColorIndex":2,
                        "proposedStartUtc":"2027-01-06T10:00:00Z","durationMinutes":45,"locationType":"InPerson",
                        "agenda":"Pitch 2","status":"Pending","proposedByOther":false,"hasScheduleConflict":false,
                        "isTerritoryGroup":false,"day":"2027-01-06"}
                     ],
                     "entries":[
                       {"id":"66666666-6666-6666-6666-666666666666","kind":"BlockedTime","title":"Admin block",
                        "notes":"Reports","startUtc":"2027-01-05T14:00:00Z","durationMinutes":60,"wholesalerBusinessId":null,
                        "wholesalerName":null,"relatedMeetingId":null,"region":null,"isCompleted":false}
                     ],
                     "territoryGroups":[
                       {"region":"Cork","weekStart":"2027-01-04","meetingCount":2,"meetingIds":["11111111-1111-1111-1111-111111111111"]}
                     ]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync("/meetings/calendar?view=week&date=2027-01-04");
        foreach (string text in new[] { "Territory Group", "cal-entry--confirmed", "cal-entry--pending", "Admin block", "Reserve blocked time", "Emerald Growers", "Midleton Mart" })
            Assert.Contains(text, html);
    }

    [Fact]
    public async Task Should_RenderPostMeetingLogFormNoShowPromptAndReadOnlyAuditTrail()
    {
        const string meetingId = "77777777-7777-7777-7777-777777777777";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                [$"/api/v1/meetings/{meetingId}/log"] = (HttpStatusCode.OK, $$"""
                    {"meetingId":"{{meetingId}}","wholesalerName":"Emerald Growers","retailerName":"Cobh Shop",
                     "proposedStartUtc":"2027-01-01T10:00:00Z","durationMinutes":30,"status":"Completed",
                     "canEdit":false,"readOnlyAfterUtc":"2027-01-08T10:00:00Z","promptReschedule":true,
                     "log":{"id":"11111111-1111-1111-1111-111111111111","attendanceOutcome":"NoShow","overallResult":"Neutral",
                      "notes":"Owner unavailable","orderPlaced":false,"productsDiscussed":[],
                      "createdAtUtc":"2027-01-01T11:00:00Z","updatedAtUtc":"2027-01-02T11:00:00Z",
                      "readOnlyAfterUtc":"2027-01-08T10:00:00Z",
                      "edits":[{"id":"22222222-2222-2222-2222-222222222222","editedAtUtc":"2027-01-02T11:00:00Z",
                        "changedFields":"Notes","previousAttendanceOutcome":"NoShow","previousOverallResult":"Neutral",
                        "previousNotes":"Initial","previousOrderPlaced":false}]},
                     "wholesalerProducts":[]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync($"/meetings/{meetingId}/log");
        foreach (string text in new[] { "No Show recorded", "Send reschedule request", "Recorded outcome (read-only)", "Edit audit trail", "Owner unavailable" })
            Assert.Contains(text, html);
        Assert.DoesNotContain("Save post-meeting log", html);
    }

    [Fact]
    public async Task Should_RenderPreMeetingBriefingWithNewProspectAndPrivateNotes()
    {
        const string meetingId = "77777777-7777-7777-7777-777777777777";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                [$"/api/v1/meetings/{meetingId}/briefing"] = (HttpStatusCode.OK, $$"""
                    {"meetingId":"{{meetingId}}","wholesalerName":"Emerald Growers",
                     "proposedStartUtc":"2027-01-10T10:00:00Z","durationMinutes":30,"locationType":"InPerson",
                     "agenda":"Spring intro","status":"Confirmed",
                     "retailerProfile":{"name":"Cobh Shop","place":"Cobh, Co. Cork","addressLine1":"1 Main",
                       "addressLine2":null,"postcode":"P24 AB12","contactEmail":"shop@example.ie","phone":"021 555 0100",
                       "joinedAtUtc":"2026-06-01T10:00:00Z"},
                     "purchaseHistory":[],"teamLogs":[],"openOpportunities":[],"productReferences":[],
                     "isNewProspect":true,"privatePrepNotes":"Bring price sheet"}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync($"/meetings/{meetingId}/briefing");
        foreach (string text in new[] { "Prepare for Meeting", "New prospect", "Cobh Shop", "Emerald Growers", "Private pre-meeting notes", "Bring price sheet" })
            Assert.Contains(text, html);
    }

    [Fact]
    public async Task Should_CreateAndShareACategoryBuyingGroupAndChooseProducts()
    {
        const string groups = "/api/v1/buying-groups";
        const string category = "22222222-2222-2222-2222-222222222222";
        const string group = "33333333-3333-3333-3333-333333333333";
        const string summary = $$"""
            {"id":"{{group}}","name":"Cork food club","scope":"Cork","focus":"Food","categoryId":"{{category}}",
             "memberCount":1,"targetSize":4,"deadline":"2027-01-20","status":"Forming","isMember":true,"isOrganiser":true}
            """;
        using var api = new StubApi
        {
            Respond = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == groups
                ? (HttpStatusCode.Created, $$"""{"id":"{{group}}"}""") : null,
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                [groups] = (HttpStatusCode.OK, $$"""{"items":[{{summary}}],"hasMore":false}"""),
                [$"{groups}/{group}"] = (HttpStatusCode.OK, $$"""{"group":{{summary}},"open":true,"preferredProducts":[]}"""),
                [$"{groups}/{group}/preferences/{ProductId}"] = (HttpStatusCode.NoContent, ""),
                ["/api/v1/catalogue/products"] = (HttpStatusCode.OK, $$"""
                    {"products":[{"id":"{{ProductId}}","name":"Carrots","seller":"Glen Farm","sellerRole":"Retailer"}],
                     "total":1,"hasMore":true,"counties":["Cork"],
                     "categories":[{"id":"{{category}}","name":"Food","path":"Food","count":1}]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string list = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/buying-groups");
        Assert.Contains("Cork food club", list);
        Assert.Contains("/buying-groups/new", list, StringComparison.OrdinalIgnoreCase);
        const string create = "/buying-groups/new";
        string form = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, create);
        Assert.Contains($"category:{category}", form);
        Assert.Contains($"product:{ProductId}", form);
        Assert.Contains("More products", form);
        using var noToken = await SendFormAsync(client, cookies, create, []);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var created = await SendFormAsync(client, cookies, create, new()
        {
            ["Name"] = "Cork food club", ["Focus"] = $"category:{category}", ["TargetSize"] = "4",
            ["Scope"] = "Cork", ["Deadline"] = "2027-01-20", ["__RequestVerificationToken"] = ExtractToken(form)
        });
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        string link = $"/buying-groups/{group}";
        Assert.Equal(link, created.Headers.Location?.OriginalString);
        string detail = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, link);
        Assert.Contains("Share this invitation link", detail);
        Assert.Contains("https://localhost:7203" + link, detail);
        Assert.Contains("Prefer this product", detail);
        using var saved = await SendFormAsync(client, cookies, link + "?handler=Preference", new()
        {
            ["productId"] = ProductId, ["preferred"] = "true", ["__RequestVerificationToken"] = ExtractToken(detail)
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
    }

    [Theory]
    [InlineData("/buying-groups/new")]
    [InlineData("/buying-groups/33333333-3333-3333-3333-333333333333")]
    public async Task Should_DistinguishInvalidGroupProductSearchFromAnUnavailableCatalogue(string page)
    {
        const string products = "/api/v1/catalogue/products";
        const string outage = "Part of coop-market isn't responding";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                ["/api/v1" + page] = (HttpStatusCode.OK, """
                    {"group":{"id":"33333333-3333-3333-3333-333333333333","name":"Cork food club","isMember":true,
                     "categoryId":"22222222-2222-2222-2222-222222222222","focus":"Food"},"open":true,"preferredProducts":[]}
                    """),
                [products] = (HttpStatusCode.BadRequest, """{"errors":{"q":["Shorten your search to 160 characters or fewer."]}}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string query = new('a', 161);
        string invalid = await client.GetStringAsync($"{page}?q={query}");
        Assert.Contains("role=\"alert\"", invalid);
        Assert.Contains("Shorten your search to 160 characters or fewer.", invalid);
        Assert.Contains($"value=\"{query}\"", invalid);
        Assert.DoesNotContain(outage, invalid);

        api.Responses[products] = (HttpStatusCode.ServiceUnavailable, "");
        Assert.Contains(outage, await client.GetStringAsync(page));
    }

    [Fact]
    public async Task Should_RenderActiveCustomerRailAndAvailableSellerPages()
    {
        using var customerApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/listings/nearby"] = (HttpStatusCode.OK, """{"place":"Cork","listings":[],"hasMore":false}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> customerFactory = CreateFactory(customerApi);
        using HttpClient customerClient = CreateClient(customerFactory, Alice);

        string listings = await customerClient.GetStringAsync("/listings?place=Cork");
        Assert.Contains("class=\"side-rail\"", listings);
        Assert.Contains("aria-current=\"page\" href=\"/listings\">Local sharing</a>", listings, StringComparison.OrdinalIgnoreCase);
        string rail = Regex.Match(listings, "<aside class=\"side-rail\">.*?</aside>", RegexOptions.Singleline).Value;
        Assert.DoesNotContain("Cart", rail);
        Assert.Contains("href=\"/cart\"", listings); // the icon in the top bar is the only way there

        using var wholesalerApi = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, IncompleteWholesalerJson) }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> wholesalerFactory = CreateFactory(wholesalerApi);
        using HttpClient wholesalerClient = CreateClient(wholesalerFactory, Alice);

        string wholesalerHome = await wholesalerClient.GetStringAsync("/");
        Assert.Contains("class=\"side-rail\"", wholesalerHome);
        Assert.Contains("href=\"/commerce/affiliations\">Affiliations</a>", wholesalerHome, StringComparison.OrdinalIgnoreCase);

        using var salespersonApi = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}""") }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> salespersonFactory = CreateFactory(salespersonApi);
        using HttpClient salespersonClient = CreateClient(salespersonFactory, Alice);

        string salespersonHome = await salespersonClient.GetStringAsync("/");
        Assert.Contains("class=\"side-rail\"", salespersonHome);
        Assert.Contains("href=\"/commerce/wholesalers\">Wholesalers</a>", salespersonHome, StringComparison.OrdinalIgnoreCase);

        using var retailerApi = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Retailer"],"defaultRole":"Retailer","needsBusinessProfile":true,"business":null}""") }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> retailerFactory = CreateFactory(retailerApi);
        using HttpClient retailerClient = CreateClient(retailerFactory, Alice);

        string retailerHome = await retailerClient.GetStringAsync("/");
        Assert.Contains("class=\"side-rail\"", retailerHome);
        Assert.Contains("href=\"/products\">My catalogue</a>", retailerHome, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_RenderWholesalersAndAffiliationsPages_AndEnforceRoleAccess()
    {
        using var spApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/commerce/wholesalers"] = (HttpStatusCode.OK, """{"wholesalers":[{"businessId":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","place":"Cobh, Co. Cork","affiliationId":null,"affiliationStatus":null}],"hasMore":false}"""),
                ["/api/v1/commerce/me/wholesalers"] = (HttpStatusCode.OK, """{"active":[],"pending":[{"id":"22222222-2222-2222-2222-222222222222","businessId":"33333333-3333-3333-3333-333333333333","businessName":"Atlantic Catch","place":"Killybegs, Co. Donegal","status":"Pending","note":"Covering west coast","requestedAtUtc":"2026-12-26T12:00:00+00:00","decidedAtUtc":null}]}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> spFactory = CreateFactory(spApi);
        using HttpClient spClient = CreateClient(spFactory, Alice);

        string wholesalersHtml = await spClient.GetStringAsync("/commerce/wholesalers");
        Assert.Contains("Emerald Growers", wholesalersHtml);
        Assert.Contains("Ask to represent", wholesalersHtml);
        // The name of the field starts with the words that people see, so that they can say them to voice control.
        Assert.Contains(">Note <span class=\"hint\">(optional)</span><span class=\"sr-only\"> for Emerald Growers</span></label>", wholesalersHtml);
        Assert.Contains("Atlantic Catch", wholesalersHtml);
        Assert.Contains("Withdraw request", wholesalersHtml);
        Assert.Contains("You don't represent any wholesalers yet.", WebUtility.HtmlDecode(wholesalersHtml));
        Assert.Equal(HttpStatusCode.Forbidden, (await spClient.GetAsync("/commerce/affiliations")).StatusCode);

        using var wApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, IncompleteWholesalerJson),
                ["/api/v1/commerce/me/affiliations"] = (HttpStatusCode.OK, """{"businessId":"11111111-1111-1111-1111-111111111111","businessName":"Emerald Growers","isBusinessComplete":false,"pending":[{"id":"44444444-4444-4444-4444-444444444444","salespersonMemberId":"55555555-5555-5555-5555-555555555555","salespersonName":"Sam Rep","status":"Pending","note":"10 years in Munster","requestedAtUtc":"2026-12-26T12:00:00+00:00","decidedAtUtc":null}],"active":[{"id":"66666666-6666-6666-6666-666666666666","salespersonMemberId":"77777777-7777-7777-7777-777777777777","salespersonName":"Pat Rep","status":"Accepted","note":null,"requestedAtUtc":"2026-12-25T12:00:00+00:00","decidedAtUtc":"2026-12-26T10:00:00+00:00"}]}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> wFactory = CreateFactory(wApi);
        using HttpClient wClient = CreateClient(wFactory, Alice);

        string affiliationsHtml = await wClient.GetStringAsync("/commerce/affiliations");
        Assert.Contains("business profile", affiliationsHtml);
        Assert.Contains("Sam Rep", affiliationsHtml);
        Assert.Contains("10 years in Munster", affiliationsHtml);
        Assert.Contains("Accept", affiliationsHtml);
        Assert.Contains("Decline", affiliationsHtml);
        Assert.Contains("Pat Rep", affiliationsHtml);
        Assert.Contains("End affiliation", affiliationsHtml);
        Assert.Equal(HttpStatusCode.Forbidden, (await wClient.GetAsync("/commerce/wholesalers")).StatusCode);
    }

    [Fact]
    public async Task Should_RenderAccountSettingsWithRoleAppropriateLinks()
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = await client.GetStringAsync("/account/settings");

        Assert.Contains("<h1>Account settings</h1>", html);
        Assert.Contains("/Account/Manage?client=coopmarket-web&amp;returnPage=%2Faccount%2Fsettings", html);
        Assert.Contains("Name, email and password", html);
        Assert.Contains("href=\"/account/notifications\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Email notifications", html);
        Assert.Contains("href=\"/account/payouts\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/commerce/roles\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/commerce/business\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/Members/Location\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/Members/Blocked\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/Account/Download\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"/Account/Delete\"", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_RenderNotificationsPageWithAllFiveGroupsAndMandatoryNotice()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/alerts/email-preferences"] = (HttpStatusCode.OK,
                    """{"requestsAndMessages":true,"loansAndReturns":false,"reviewsAndVouches":true,"reportsAndClaims":false,"business":true}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = await client.GetStringAsync("/account/notifications");

        Assert.Contains("<h1>Email notifications</h1>", html);
        Assert.Contains("Requests and messages", html);
        Assert.Contains("Loans and returns", html);
        Assert.Contains("Reviews and vouches", html);
        Assert.Contains("Reports and claims", html);
        Assert.Contains("Business", html);
        Assert.Contains("always sent", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never sends marketing emails", html, StringComparison.OrdinalIgnoreCase);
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
    public async Task Should_RenderAccessibleValidationErrors_WithoutDanglingDescribedBy_OnWholesalersSearchAndAffiliationRequests()
    {
        Guid firstBusinessId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid secondBusinessId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        Guid noteRequestId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        Guid missingBusinessRequestId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        string twoWholesalersJson =
            $$"""{"wholesalers":[{"businessId":"{{firstBusinessId}}","name":"Emerald Growers","place":"Cobh, Co. Cork","affiliationId":null,"affiliationStatus":null},{"businessId":"{{secondBusinessId}}","name":"Atlantic Catch","place":"Killybegs, Co. Donegal","affiliationId":null,"affiliationStatus":null}],"hasMore":false}""";

        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/commerce/wholesalers"] = (HttpStatusCode.OK, twoWholesalersJson),
                ["/api/v1/commerce/me/wholesalers"] = (HttpStatusCode.OK, """{"active":[],"pending":[]}"""),
                [$"/api/v1/commerce/affiliations/{noteRequestId}"] = (HttpStatusCode.BadRequest, """{"errors":{"note":["Enter a note of up to 500 characters."]}}"""),
                [$"/api/v1/commerce/affiliations/{missingBusinessRequestId}"] = (HttpStatusCode.BadRequest, """{"errors":{"businessId":["Choose a wholesaler."]}}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        string initialHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/commerce/wholesalers");
        string token = ExtractToken(initialHtml);
        AssertNoDanglingAriaDescribedBy(initialHtml);

        // 1. Overlong note on the first wholesaler card only marks that card invalid and preserves text.
        string overlongNote = new('x', 501);
        using (HttpResponseMessage noteResponse = await SendFormAsync(client, cookies, "/commerce/wholesalers?handler=Request", new()
        {
            ["__RequestVerificationToken"] = token,
            ["requestId"] = noteRequestId.ToString(),
            ["businessId"] = firstBusinessId.ToString(),
            ["note"] = overlongNote,
            ["query"] = "",
            ["pageNumber"] = "1"
        }))
        {
            Assert.Equal(HttpStatusCode.OK, noteResponse.StatusCode);
            string html = await noteResponse.Content.ReadAsStringAsync();

            Assert.Contains($"id=\"note-{firstBusinessId}-error\" class=\"field-validation-error\">Enter a note of up to 500 characters.</span>", html);
            Assert.Contains($"id=\"note-{firstBusinessId}\"", html);
            Assert.Contains($"aria-describedby=\"note-{firstBusinessId}-error\"", html);
            Assert.Contains(overlongNote, html);

            Match firstTextarea = Regex.Match(html, $@"<textarea\b[^>]*id=""note-{firstBusinessId}""[^>]*>", RegexOptions.Singleline);
            Assert.True(firstTextarea.Success);
            Assert.Contains("aria-invalid=\"true\"", firstTextarea.Value);
            Assert.Contains("class=\"input-validation-error\"", firstTextarea.Value);
            Assert.Contains($"aria-describedby=\"note-{firstBusinessId}-error\"", firstTextarea.Value);

            Match secondTextarea = Regex.Match(html, $@"<textarea\b[^>]*id=""note-{secondBusinessId}""[^>]*>", RegexOptions.Singleline);
            Assert.True(secondTextarea.Success);
            Assert.DoesNotContain("aria-invalid", secondTextarea.Value);
            Assert.DoesNotContain("input-validation-error", secondTextarea.Value);
            Assert.DoesNotContain("aria-describedby", secondTextarea.Value);
            Assert.DoesNotContain($"id=\"note-{secondBusinessId}-error\"", html);

            AssertNoDanglingAriaDescribedBy(html);
        }

        // 2. Empty businessId surfaces "Choose a wholesaler." in the alert region.
        using (HttpResponseMessage businessResponse = await SendFormAsync(client, cookies, "/commerce/wholesalers?handler=Request", new()
        {
            ["__RequestVerificationToken"] = token,
            ["requestId"] = missingBusinessRequestId.ToString(),
            ["businessId"] = Guid.Empty.ToString(),
            ["note"] = "",
            ["query"] = "",
            ["pageNumber"] = "1"
        }))
        {
            Assert.Equal(HttpStatusCode.OK, businessResponse.StatusCode);
            string html = await businessResponse.Content.ReadAsStringAsync();

            Assert.Contains("role=\"alert\">Choose a wholesaler.</div>", html);
            AssertNoDanglingAriaDescribedBy(html);
        }

        // 3. Overlong search query renders #query-error and links #query via aria-invalid and aria-describedby.
        api.Responses["/api/v1/commerce/wholesalers"] = (HttpStatusCode.BadRequest, """{"errors":{"query":["Enter a search of up to 120 characters."]}}""");
        string overlongQuery = new('a', 121);
        string queryErrorHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/commerce/wholesalers?query={overlongQuery}");

        Match queryInput = Regex.Match(queryErrorHtml, @"<input\b[^>]*id=""query""[^>]*>", RegexOptions.Singleline);
        Assert.True(queryInput.Success);
        Assert.Contains("aria-invalid=\"true\"", queryInput.Value);
        Assert.Contains("aria-describedby=\"query-error\"", queryInput.Value);
        Assert.Contains("id=\"query-error\"", queryErrorHtml);
        Assert.Contains("Enter a search of up to 120 characters.", queryErrorHtml);
        AssertNoDanglingAriaDescribedBy(queryErrorHtml);
    }

    [Fact]
    public async Task Should_RenderAccessibleValidationErrors_WithoutDanglingDescribedBy_OnRolesPage()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, EmptyCommerceJson),
                ["/api/v1/commerce/me/roles"] = (HttpStatusCode.BadRequest, """{"errors":{"roles":["Choose at least one role."],"defaultRole":["Choose which role to start in."]}}""")
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        string initialHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/commerce/roles");
        string token = ExtractToken(initialHtml);

        using HttpResponseMessage response = await SendFormAsync(client, cookies, "/commerce/roles", new()
        {
            ["__RequestVerificationToken"] = token
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync();

        Assert.Contains("id=\"SelectedRoles-error\"", html);
        Assert.Contains("Choose at least one role.", html);
        Assert.Contains("id=\"DefaultRole-error\"", html);
        Assert.Contains("Choose which role to start in.", html);
        Assert.Contains("aria-describedby=\"SelectedRoles-error\"", html);
        Assert.Contains("aria-describedby=\"DefaultRole-error\"", html);
        AssertNoDanglingAriaDescribedBy(html);
    }

    private static void AssertNoDanglingAriaDescribedBy(string html)
    {
        HashSet<string> ids = Regex.Matches(html, @"\bid=""([^""]+)""", RegexOptions.IgnoreCase)
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (Match describedBy in Regex.Matches(html, @"\baria-describedby=""([^""]+)""", RegexOptions.IgnoreCase))
        {
            foreach (string token in describedBy.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                Assert.True(ids.Contains(token), $"Dangling aria-describedby reference '{token}' not found in rendered HTML IDs.");
            }
        }
    }

    [Theory]
    [InlineData(EmptyCommerceJson)]
    [InlineData("""{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Customer"],"defaultRole":"Customer","needsBusinessProfile":false,"business":null}""")]
    [InlineData("""{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}""")]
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
        Assert.Contains("role-pill--wholesaler", home);
        Assert.Contains("action=\"/commerce/switch-role\"", home, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(">Switch to Customer</button>", home);

        // Form page links to the intermediate confirmation page.
        string business = await client.GetStringAsync("/commerce/business");
        Assert.Contains("role-pill--wholesaler", business);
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

        // 1. Switch from Wholesaler to Customer.
        string home = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        string token = ExtractToken(home);
        using HttpResponseMessage switchToCustomer = await SendFormAsync(
            client, cookies, "/commerce/switch-role",
            new() { ["role"] = "Customer", ["returnUrl"] = "/", ["__RequestVerificationToken"] = token });
        Assert.Equal(HttpStatusCode.Redirect, switchToCustomer.StatusCode);
        Assert.Equal("/", switchToCustomer.Headers.Location?.OriginalString);
        Assert.Contains(cookies.GetAllCookies(), c => c.Name == RoleSessionCookie.CookieName);

        // 2. Subsequent requests send X-Active-Role: Customer, show Customer rail and forbid /commerce/business.
        api.ActiveRoleHeaders.Clear();
        string customerHome = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/");
        Assert.Contains("role-pill--customer", customerHome);
        Assert.Contains("class=\"side-rail\"", customerHome);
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

    [Fact]
    public async Task Should_IdentifyEachImageAndRestockActionIncludingUnavailableProducts()
    {
        string[] ids = [MemberId, ProductId, OrderId];
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/catalogue/me/products"] = (HttpStatusCode.OK, $$"""
                    {"complete":true,"categories":[],"products":[{"id":"{{ProductId}}","name":"Carrots","state":"Active",
                    "sku":"SKU1","description":"Fresh","version":"AA==","imageIds":["{{MemberId}}","{{ProductId}}","{{OrderId}}"],
                    "unit":"box","minimumOrderQuantity":1}]}
                    """),
                ["/api/v1/catalogue/me/restock"] = (HttpStatusCode.OK, $$"""
                    [{"productId":"{{MemberId}}","name":"Carrots","requestedAtUtc":"2026-07-01T10:00:00Z"},
                     {"productId":"{{ProductId}}","name":null,"requestedAtUtc":"2026-07-01T11:00:00Z"},
                     {"productId":"{{OrderId}}","name":null,"requestedAtUtc":"2026-07-01T12:00:00Z"}]
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string products = await client.GetStringAsync($"/products?edit={ProductId}");
        string list = Regex.Match(products, @"<ol>.*?</ol>", RegexOptions.Singleline).Value;
        var images = Regex.Matches(list, "<li>.*?</li>", RegexOptions.Singleline);
        Assert.Equal(3, images.Count);
        string restock = await client.GetStringAsync("/catalogue/restock");
        for (int i = 0; i < ids.Length; i++)
        {
            string item = images[i].Value;
            Assert.Equal(i > 0, item.Contains($"Move earlier<span class=\"sr-only\"> image {i + 1}</span>"));
            Assert.Equal(i < 2, item.Contains($"Move later<span class=\"sr-only\"> image {i + 1}</span>"));
            Assert.Contains($">Remove image {i + 1}</summary>", item);
            Assert.Contains($">Confirm removal of image {i + 1}</button>", item);
            string removal = item[item.IndexOf("<details", StringComparison.Ordinal)..];
            Assert.Contains($"name=\"imageId\" value=\"{ids[i]}\"", removal);
            Assert.Contains("name=\"action\" value=\"remove\"", removal);
            Assert.Contains($"aria-labelledby=\"restock-{ids[i]}\"", restock);
            Assert.Contains($"<h2 id=\"restock-{ids[i]}\"", restock);
            string name = i == 0 ? "Carrots" : "unavailable product";
            Assert.Contains($"Cancel restock notification<span class=\"sr-only\"> for {name}, request {i + 1}</span>", restock);
        }
    }

    [Fact]
    public async Task Should_ShowDraftAndExplainMissingPhotoOnPublish()
    {
        Guid id = Guid.NewGuid();
        const string url = "/api/v1/catalogue/me/products";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [url] = (HttpStatusCode.OK, $$"""
                    {"complete":true,"categories":[],"products":[{"id":"{{id}}","name":"Carrots","state":"Draft",
                    "sku":"SKU1","description":"Fresh","version":"AA==","imageIds":[],"unit":"box","minimumOrderQuantity":1}]}
                    """),
                [$"{url}/{id}/actions"] = (HttpStatusCode.BadRequest,
                    """{"errors":{"product":["At least one product image is required to publish."]}}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/products?edit={id}");
        Assert.Contains("Carrots", html);
        Assert.Contains("DRAFT", html);
        Assert.Contains("Upload images", html);
        using var result = await SendFormAsync(client, cookies, "/products?handler=Change", new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html),
            ["Edit"] = id.ToString(), ["Version"] = "AA==", ["action"] = "publish"
        });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Contains("At least one product image is required to publish.", await result.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_OfferVolumePricingOnlyToWholesalers(bool wholesale)
    {
        Guid id = Guid.NewGuid();
        string role = wholesale ? "Wholesaler" : "Retailer";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", role)),
                [$"/api/v1/catalogue/me/products/{id}/prices"] = (HttpStatusCode.OK, $$"""
                    {"name":"Carrots","version":"AQ==","sellerRole":"{{role}}","minimumOrderQuantity":5,
                     "noVat":false,"vatRate":23,"unitPrice":10,"tiers":[],"preview":[]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string path = $"/products/{id}/prices";
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, path);
        Assert.Contains("Prices for Carrots", html);
        Assert.Contains($"?edit={id}", html);
        Assert.Contains("Sale price", html);
        Assert.Equal(wholesale, html.Contains("From quantity"));
        Assert.Equal(wholesale, html.Contains("Buyer role"));
        if (wholesale)
        {
            using var invalid = await SendFormAsync(client, cookies, path, new()
            {
                ["__RequestVerificationToken"] = ExtractToken(html),
                ["UnitPrice"] = "invalid", ["Rows[0].Quantity"] = "invalid"
            });
            string errors = await invalid.Content.ReadAsStringAsync();
            AssertFieldError(errors, "UnitPrice", "UnitPrice-error");
            AssertFieldError(errors, "Rows[0].Quantity", "Rows_0__Quantity-error");
        }
        api.Responses[$"/api/v1/catalogue/me/products/{id}/prices"] = (HttpStatusCode.NoContent, "");
        using var result = await SendFormAsync(client, cookies, path, new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html),
            ["Version"] = "AQ==", ["UnitPrice"] = "10.00", ["VatRate"] = "23"
        });
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
    }

    [Fact]
    public async Task Should_ShowProductDetailsAndBusinessDisclosureInTheBuyersRole()
    {
        const string id = "11111111-1111-1111-1111-111111111111";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [$"/api/v1/catalogue/products/{id}"] = (HttpStatusCode.OK, """
                    {"id":"11111111-1111-1111-1111-111111111111","name":"Carrots","description":"Washed","unit":"box",
                    "highlights":"Organic","specifications":"Box of twelve","minimumOrderQuantity":5,"stockStatus":"In stock",
                    "images":["22222222-2222-2222-2222-222222222222"],"quantity":5,"breadcrumbs":[],
                    "price":{"unitPrice":8,"vatLabel":"Excludes VAT","tiers":[{"quantity":1,"unitPrice":8}]},
                    "seller":{"business":{"id":"33333333-3333-3333-3333-333333333333","role":"Wholesaler","name":"Farm",
                    "contactEmail":"farm@example.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","place":"Cork",
                    "addressLine1":"Quay Street","joinedAtUtc":"2026-03-10T12:00:00Z"},"collection":true,"fees":{"Antrim":0}}}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync($"/catalogue/{id}");
        foreach (var text in new[] { "Carrots, image 1", "Washed", "Organic", "Box of twelve", "Volume prices",
                     "10 March 2026", "farm@example.ie", "Free delivery", "Quay Street", "IE1234567T", "Full seller profile" })
            Assert.Contains(text, html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepMultipleSellersAcrossPagesAndExpandBothFilterLists(bool returning)
    {
        var sellers = Enumerable.Range(1, 7).Select(i => new SellerFilterDto(Guid.NewGuid(), $"Shop {i}", returning && i == 1)).ToArray();
        var roots = Enumerable.Range(1, 7).Select(i => new CategoryDto(Guid.NewGuid(), $"Root {i}", $"Root {i}", null, 2, i)).ToArray();
        CategoryDto child = new(Guid.NewGuid(), "Root 6 / Lemons", "Lemons", roots[5].Id, 2);
        var products = Enumerable.Range(1, 4).Select(i => new
        {
            id = Guid.NewGuid(), name = $"Lemons {i}", seller = "Shop 1", sellerRole = "Retailer",
            unitPrice = 3, vatLabel = "Includes VAT", unit = "bag", minimumOrderQuantity = 1,
            stockStatus = "In stock", imageId = Guid.NewGuid()
        });
        string response = System.Text.Json.JsonSerializer.Serialize(new
        {
            products, total = 60, hasMore = true, counties = new[] { "Cork" }, sellers, categories = roots.Append(child)
        });
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson.Replace("Wholesaler", "Customer", StringComparison.Ordinal)),
                ["/api/v1/catalogue/products"] = (HttpStatusCode.OK, response)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string url = $"/catalogue?q=lemon&business={sellers[0].Id}&business={sellers[6].Id}";
        string html = WebUtility.HtmlDecode(await client.GetStringAsync(url + "&number=2"));
        Assert.Equal(returning, html.Contains("Previously ordered from", StringComparison.Ordinal));
        Assert.Contains("See all categories", html);
        Assert.Contains("See all retailers", html);
        Assert.Contains("Remove Shop 7", html);
        Assert.Contains($"/catalogue?q=lemon&business={sellers[0].Id}\"", html);
        Assert.Contains($"/catalogue?q=lemon&number=3&business={sellers[0].Id}&business={sellers[6].Id}", html);
        Assert.Contains($"category={child.Id}&business={sellers[0].Id}&business={sellers[6].Id}", html);
    }

    [Fact]
    public async Task Should_KeepQueryAndSortWhenClearingFilters()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/catalogue/products"] = (HttpStatusCode.OK, """
                    {"products":[{"id":"11111111-1111-1111-1111-111111111111","name":"Carrots","seller":"Glen Farm",
                    "sellerRole":"Retailer","unitPrice":10.00,"vatLabel":"Excludes VAT","unit":"box","minimumOrderQuantity":5,
                    "stockStatus":"Low stock","imageId":"22222222-2222-2222-2222-222222222222"}],
                    "total":1,"hasMore":false,"counties":["Cork"],"categories":[]}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = WebUtility.HtmlDecode(await client.GetStringAsync("/catalogue?q=carrots&sort=price&min=6&county=Cork"));
        Assert.Contains("Glen Farm", html);
        Assert.Contains("Not yet rated", html);
        Assert.Contains("Minimum 5", html);
        Assert.Contains("Low stock", html);
        Assert.Contains("aria-label=\"Product layout\"", html);
        Assert.Contains("value=\"grid\" checked", html);
        Assert.Contains("value=\"list\"", html);
        Assert.Contains("Remove Delivery to Cork", html);
        Assert.Contains("/catalogue?q=carrots&sort=price&min=6", html);
        Assert.Contains("/catalogue?q=carrots&sort=price\">Clear all filters", html);
        Assert.DoesNotContain("<details class=\"catalogue-filters\" open", html);
    }

    [Fact]
    public async Task Should_KeepCatalogueInputsAndLinkFieldErrors_WithoutShowingFallbackProducts()
    {
        const string endpoint = "/api/v1/catalogue/products";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [endpoint] = (HttpStatusCode.OK, $$"""
                    {"products":[],"total":33,"hasMore":true,"counties":["Cork","Kerry"],
                    "categories":[{"id":"{{ProductId}}","name":"Roots","path":"Produce / Roots"}]}
                    """)
            },
            Respond = request => request.RequestUri!.AbsolutePath == endpoint && request.RequestUri.Query.Length > 0
                ? (HttpStatusCode.BadRequest, """{"errors":{"min":["Lower the minimum price."],"max":["Raise the maximum price."]}}""")
                : null
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync($"/catalogue?q=carrots&sort=price&min=6&max=3&county=Cork&category={ProductId}");

        Assert.Contains("role=\"alert\">Correct the fields below and try again.", html);
        Assert.Contains("<details class=\"catalogue-filters\" open", html);
        Assert.Contains("value=\"carrots\"", html);
        Assert.Contains("value=\"price\" selected", html);
        Assert.Contains("value=\"6\"", html);
        Assert.Contains("value=\"3\"", html);
        Assert.Contains("selected=\"selected\">Cork", html);
        Assert.Contains(">Kerry</option>", html);
        Assert.Contains("selected=\"selected\">Produce / Roots", html);
        Assert.Contains("Lower the minimum price.", html);
        Assert.Contains("Raise the maximum price.", html);
        AssertFieldError(html, "min", "min-error");
        AssertFieldError(html, "max", "max-error");
        Assert.DoesNotContain("33 products", html);
        Assert.DoesNotContain("No matching products", html);
        Assert.DoesNotContain("Product pages", html);

        api.Respond = request => request.RequestUri!.AbsolutePath == endpoint && request.RequestUri.Query.Length > 0
            ? (HttpStatusCode.BadRequest, """{"errors":{"q":["Shorten your search."]}}""")
            : null;
        string longQuery = await client.GetStringAsync("/catalogue?q=" + new string('a', 161));
        AssertFieldError(longQuery, "q", "q-error");
        Assert.DoesNotContain("header-search-input-error", longQuery);
    }

    [Fact]
    public async Task Should_AllowCorrectionOfMalformedFilters_EvenWhenOptionsAreUnavailable()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/catalogue/products"] = (HttpStatusCode.ServiceUnavailable, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync("/catalogue?q=carrots&min=oops&moq=1.5&category=bad&county=Cork");
        Assert.Contains("<details class=\"catalogue-filters\" open", html);
        Assert.Contains("value=\"oops\"", html);
        Assert.Contains("value=\"1.5\"", html);
        Assert.Contains("value=\"Cork\"", html);
        Assert.Contains("Enter a minimum price in euro", html);
        AssertFieldError(html, "min", "min-error");
        AssertFieldError(html, "moq", "moq-error");
        AssertFieldError(html, "category", "category-error");
        Assert.DoesNotContain("isn't responding", html);

        string outage = await client.GetStringAsync("/catalogue?q=carrots");
        Assert.Contains("isn't responding", outage);
        Assert.DoesNotContain("Correct the fields", outage);
    }

    [Fact]
    public async Task Should_RenderDeliveryFeesWithDistinctCountyFields()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/catalogue/me/delivery"] = (HttpStatusCode.OK,
                    """{"version":"00000000-0000-0000-0000-000000000000","collection":true,"fees":{"Antrim":0,"Cork":4.50,"Donegal":null}}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/products/delivery");
        Assert.Contains("Fees[Antrim]", html);
        Assert.Contains("Fees[Cork]", html);
        Assert.Contains("Fees[Donegal]", html);
        Assert.Contains("4.50", html);

        using var invalid = await SendFormAsync(client, cookies, "/products/delivery", new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html), ["Fees[Cork]"] = "bad", ["Fees[Antrim]"] = "0"
        });
        AssertFieldError(await invalid.Content.ReadAsStringAsync(), "Fees[Cork]", "Fees_Cork_-error");
    }

    [Fact]
    public async Task Should_ShowStockFloorAndStatusOnInventoryPage()
    {
        Guid id = Guid.NewGuid();
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [$"/api/v1/catalogue/me/products/{id}/inventory"] = (HttpStatusCode.OK, """
                    {"name":"Carrots","sku":"C1","unit":"box","version":"AQ==","available":12,"reserved":8,
                     "incoming":5,"sellable":4,"lowStockThreshold":10,"stockStatus":"Low stock","stockUpdatedAtUtc":"2026-07-01T10:00:00Z"}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string path = $"/products/{id}/inventory";
        string html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, path);
        Assert.Contains("Inventory for Carrots", html);
        Assert.Contains("Low stock", html);
        Assert.Contains("4 sellable", html);
        Assert.Contains("min=\"8\"", html);
        Assert.DoesNotContain("No stock set", html);
        Assert.DoesNotContain(" open=", html);
        Assert.Contains("id=\"available-error\" role=\"alert\" aria-live=\"polite\"", html);
        Assert.Contains("id=\"threshold-error\" role=\"alert\" aria-live=\"polite\"", html);

        using var invalid = await SendFormAsync(client, cookies, path, new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html), ["Available"] = "9", ["LowStockThreshold"] = "bad"
        });
        string errors = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("Correct the fields below and try again.", errors);
        AssertFieldError(errors, "LowStockThreshold", "threshold-error");
    }

    private const string ProductId = "11111111-1111-1111-1111-111111111111";

    public static TheoryData<string, string, string, string, string, HttpStatusCode?> CommerceOutages()
    {
        var cases = new TheoryData<string, string, string, string, string, HttpStatusCode?>();
        foreach (HttpStatusCode? status in new HttpStatusCode?[] { HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, null })
        {
            cases.Add($"/products/{ProductId}/inventory", $"/api/v1/catalogue/me/products/{ProductId}/inventory",
                "Inventory unavailable", "/products", "Back to my products", status);
            cases.Add($"/products/{ProductId}/prices", $"/api/v1/catalogue/me/products/{ProductId}/prices",
                "Product prices unavailable", "/products", "Back to my products", status);
            cases.Add($"/buyers/{ProductId}", $"/api/v1/credit/buyers/{ProductId}",
                "Buyer unavailable", "/buyers", "Back to buyers and credit", status);
            cases.Add($"/catalogue/{ProductId}", $"/api/v1/catalogue/products/{ProductId}",
                "Product unavailable", "/catalogue", "Back to product catalogue", status);
            cases.Add($"/catalogue/sellers/{MemberId}/Retailer", $"/api/v1/catalogue/sellers/{MemberId}/Retailer",
                "Seller profile unavailable", "/catalogue", "Back to product catalogue", status);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(CommerceOutages))]
    public async Task Should_ShowOneHeadingAndRecoveryLink_WhenCommerceApiFails(
        string path, string endpoint, string heading, string href, string linkText, HttpStatusCode? status)
    {
        using var api = new StubApi
        {
            Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) },
            Respond = request => request.RequestUri!.AbsolutePath == endpoint
                ? (status ?? throw new HttpRequestException("API unreachable"), "")
                : null
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = await client.GetStringAsync(path);
        string main = Regex.Match(html, "<main\\b.*?</main>", RegexOptions.Singleline).Value;

        Assert.Contains($"<title>{heading} - coop-market</title>", html);
        Assert.Single(Regex.Matches(main, "<h1\\b"));
        Assert.Contains($"<h1>{heading}</h1>", main);
        Assert.Single(Regex.Matches(main, "role=\"alert\""));
        Assert.Single(Regex.Matches(main, "<a\\b"));
        Assert.Contains($"href=\"{href}\">{linkText}</a>", main);
    }


    private static string ProductJson(string stock = "In stock", bool isYours = false) => $$$$"""
        {"id":"{{{{ProductId}}}}","name":"Carrots","description":"Washed","unit":"box","minimumOrderQuantity":5,
        "stockStatus":"{{{{stock}}}}","images":["22222222-2222-2222-2222-222222222222"],"quantity":5,"breadcrumbs":[],
        "isYours":{{{{(isYours ? "true" : "false")}}}},"price":{"unitPrice":8,"vatLabel":"Excludes VAT","tiers":[]},
        "seller":{"business":{"id":"33333333-3333-3333-3333-333333333333","role":"Wholesaler","name":"Farm",
        "contactEmail":"farm@example.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","place":"Cork",
        "addressLine1":"Quay Street","joinedAtUtc":"2026-03-10T12:00:00Z"},"collection":true,"fees":{}}}
        """;

    private const string CartJson = $$$$"""
        {"total":94,"sellers":[
        {"businessId":"33333333-3333-3333-3333-333333333333","name":"Farm","role":"Wholesaler","contactEmail":"farm@example.ie",
        "term":"Net30","isOnHold":true,"subtotal":94,"lines":[
        {"productId":"{{{{ProductId}}}}","name":"Carrots","unit":"box","imageId":"22222222-2222-2222-2222-222222222222",
        "quantity":5,"minimumOrderQuantity":5,"unitPrice":8,"vatLabel":"Excludes VAT","priceSeen":7.5,"total":40},
        {"productId":"44444444-4444-4444-4444-444444444444","name":"Bread","unit":"loaf",
        "imageId":"22222222-2222-2222-2222-222222222222","quantity":9,"minimumOrderQuantity":1,"unitPrice":6,
        "vatLabel":"Excludes VAT","total":54,"problem":"ShortStock","left":3}]},
        {"businessId":"55555555-5555-5555-5555-555555555555","subtotal":0,"lines":[
        {"productId":"66666666-6666-6666-6666-666666666666","name":"Old jam","unit":"jar","quantity":2,"problem":"Withdrawn"}]}]}
        """;

    [Theory]
    [InlineData("In stock", false, true, false)]
    [InlineData("Out of stock", false, true, true)]
    [InlineData("In stock", true, false, false)]
    public async Task Should_OfferToBuyOnlyWhatIsInStockAndNotTheirOwn(string stock, bool isYours, bool isOffered, bool isDisabled)
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [$"/api/v1/catalogue/products/{ProductId}"] = (HttpStatusCode.OK, ProductJson(stock, isYours))
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = WebUtility.HtmlDecode(await client.GetStringAsync($"/catalogue/{ProductId}"));
        Match button = Regex.Match(html, "<button[^>]*>Add to cart</button>");
        Assert.Equal(isOffered, button.Success);
        Assert.Equal(isDisabled, button.Value.Contains("disabled"));
        Assert.Equal(isYours, html.Contains("This is your own product"));
    }

    [Fact]
    public async Task Should_AddToTheCart_Or_ExplainOnTheProductPageWhyNot()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [$"/api/v1/catalogue/products/{ProductId}"] = (HttpStatusCode.OK, ProductJson()),
                [$"/api/v1/cart/products/{ProductId}"] = (HttpStatusCode.BadRequest,
                    """{"errors":{"quantity":["The minimum order is 5."]}}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string path = $"/catalogue/{ProductId}";
        string token = ExtractToken(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, path));

        foreach ((string entered, string message) in new[] { ("4", "The minimum order is 5."), ("lots", "Enter a whole number.") })
        {
            using var refused = await SendFormAsync(client, cookies, $"{path}?handler=Cart",
                new() { ["__RequestVerificationToken"] = token, ["quantity"] = entered });
            string html = await refused.Content.ReadAsStringAsync();
            Assert.Contains(message, html);
            Assert.Contains($"value=\"{entered}\"", html);
            Assert.Contains("aria-describedby=\"quantity-error\"", html);
        }

        api.Responses[$"/api/v1/cart/products/{ProductId}"] = (HttpStatusCode.NoContent, "");
        using var added = await SendFormAsync(client, cookies, $"{path}?handler=Cart",
            new() { ["__RequestVerificationToken"] = token, ["quantity"] = "6" });
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Contains("Added to your cart.", await SendWithCookiesAsync(client, cookies, HttpMethod.Get, path));
        using var priced = await SendFormAsync(client, cookies, $"{path}?handler=Price",
            new() { ["__RequestVerificationToken"] = token, ["quantity"] = "12" });
        Assert.EndsWith("?quantity=12", priced.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("/catalogue/products", "/api/v1/catalogue/products")]
    [InlineData("/products", "/api/v1/catalogue/me/products")]
    public async Task Should_StreamProtectedProductImagesWithoutPagePrefetch(string route, string upstream)
    {
        Guid image = Guid.NewGuid();
        string suffix = $"/{ProductId}/images/{image}";
        using var api = new StubApi();
        var paths = new System.Collections.Concurrent.ConcurrentQueue<string>();
        api.Respond = request =>
        {
            paths.Enqueue(request.RequestUri!.AbsolutePath);
            return request.Headers.IfNoneMatch.Any() ? (HttpStatusCode.NotModified, "") : (HttpStatusCode.OK, "bytes");
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        using var first = await client.GetAsync(route + suffix);
        Assert.Equal("bytes", await first.Content.ReadAsStringAsync());
        Assert.True(first.Headers.CacheControl?.Private);
        Assert.Equal($"\"{image:N}\"", first.Headers.ETag?.Tag);
        client.DefaultRequestHeaders.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await client.GetAsync(route + suffix);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        Assert.Equal(first.Headers.ETag, second.Headers.ETag);
        Assert.Equal([upstream + suffix, upstream + suffix], paths.ToArray());
    }

    [Fact]
    public async Task Should_ShareCommerceProfileAndCartCount_AndRefreshCountAfterRemoval()
    {
        int profiles = 0, counts = 0;
        using var api = new StubApi
        {
            Respond = request =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/v1/commerce/me")
                    Interlocked.Increment(ref profiles);
                if (request.RequestUri.AbsolutePath == "/api/v1/cart/count")
                    Interlocked.Increment(ref counts);
                return null;
            },
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/cart"] = (HttpStatusCode.OK, CartJson),
                ["/api/v1/cart/count"] = (HttpStatusCode.OK, """{"count":2}"""),
                [$"/api/v1/cart/products/{ProductId}"] = (HttpStatusCode.NoContent, "")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string cart = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/cart");
        Assert.Contains("3<span class=\"sr-only\"> products", cart);
        await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/commerce/business");
        Assert.Equal(0, counts);
        using var removed = await SendFormAsync(client, cookies, "/cart?handler=Remove",
            new() { ["__RequestVerificationToken"] = ExtractToken(cart), ["id"] = ProductId });
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        for (int i = 0; i < 2; i++)
            Assert.Contains("2<span class=\"sr-only\"> products",
                await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/commerce/business"));
        Assert.Equal(1, counts);
        Assert.Equal(1, profiles);
    }

    [Fact]
    public async Task Should_ShowTheCartBySeller_With_MarkersOnTheLinesThatChanged()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/cart"] = (HttpStatusCode.OK, CartJson),
                ["/api/v1/cart/count"] = (HttpStatusCode.OK, """{"count":3}"""),
                [$"/api/v1/cart/products/{ProductId}"] = (HttpStatusCode.BadRequest,
                    """{"errors":{"quantity":["Only 9 left. Enter a smaller quantity."]}}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/cart"));
        foreach (string text in new[]
                 {
                     "Farm", "The price changed from €7.50 to €8.00 per box.", "Only 3 left.", "Seller not available", "Payment: Within 30 days",
                     "This seller put your account on hold", "farm@example.ie",
                     "This product isn't for sale any more.", "€40.00", "€94.00", "VAT and delivery aren't included yet.",
                     "3<span class=\"sr-only\"> products"
                 })
            Assert.Contains(text, html);
        Assert.DoesNotContain("/catalogue/66666666", html);

        string token = ExtractToken(html);
        using var refused = await SendFormAsync(client, cookies, "/cart?handler=Quantity",
            new() { ["__RequestVerificationToken"] = token, ["id"] = ProductId, ["quantity"] = "50" });
        html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Only 9 left. Enter a smaller quantity.", html);
        Assert.Contains("value=\"50\"", html);

        using var invalid = await SendFormAsync(client, cookies, "/cart?handler=Quantity",
            new() { ["__RequestVerificationToken"] = token, ["id"] = ProductId, ["quantity"] = "bad" });
        html = await invalid.Content.ReadAsStringAsync();
        AssertFieldError(html, "quantity", $"error-{ProductId}");
        Assert.Single(Regex.Matches(html, "aria-invalid=\"true\""));

        api.Responses[$"/api/v1/cart/products/{ProductId}"] = (HttpStatusCode.NoContent, "");
        foreach (string handler in new[] { "Quantity", "Remove" })
        {
            using var changed = await SendFormAsync(client, cookies, $"/cart?handler={handler}",
                new() { ["__RequestVerificationToken"] = token, ["id"] = ProductId, ["quantity"] = "6" });
            Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        }

        api.Responses["/api/v1/cart"] = (HttpStatusCode.OK, """{"total":0,"sellers":[]}""");
        Assert.Contains("Your cart is empty.", await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/cart"));
    }

    private const string OrderId = "77777777-7777-7777-7777-777777777777";

    private static string ReviewJson(string lineProblem, string problem, string? fingerprint) => $$$"""
        {"total":47.5,"pricesIncludeVat":true,"needsBusinessProfile":false,"fingerprint":{{{(fingerprint is null ? "null" : $"\"{fingerprint}\"")}}},"sellers":[
        {"cart":{"businessId":"33333333-3333-3333-3333-333333333333","name":"Farm","role":"Wholesaler","contactEmail":"farm@example.ie",
        "term":"Net14","isOnHold":false,"subtotal":40,"lines":[{"productId":"{{{ProductId}}}","name":"Carrots","unit":"box",
        "quantity":5,"minimumOrderQuantity":5,"unitPrice":8,"vatLabel":"Includes VAT","total":40,"problem":{{{lineProblem}}},"left":3}]},
        "canCollect":true,"collects":false,"counties":["Cork","Kerry"],"problem":{{{problem}}},"creditLeft":12.3,"dueOn":"2026-07-15",
        "totals":{"goods":40,"deliveryFee":7.5,"net":38.62,"vat":8.88,"total":47.5,"vats":[{"rate":23,"net":38.62,"amount":8.88}]}}]}
        """;

    private static StubApi CheckoutApi() => new()
    {
        Responses =
        {
            ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
            ["/api/v1/checkout/contact"] = (HttpStatusCode.OK,
                """{"contact":{"name":"Ally Able","county":"Cork"},"counties":["Cork","Kerry","Mayo"]}"""),
            ["/api/v1/checkout/review"] = (HttpStatusCode.OK, ReviewJson("null", "null", "F1"))
        }
    };

    [Fact]
    public async Task Should_OrderOnlyWhatTheBuyerLookedAt()
    {
        using var api = CheckoutApi();
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/checkout"));
        foreach (string text in new[]
                 {
                     "value=\"Ally Able\"", "Farm", "5 × box at €8.00", "€7.50", "Includes €8.88 VAT.", "15 July 2026", "within 14 days",
                     "value=\"F1\"", "I'll collect this myself, for free"
                 })
            Assert.Contains(text, html);
        Assert.Contains(">Review and confirm order</summary>", html);
        Assert.NotEmpty(Button(html));
        Assert.DoesNotContain("disabled", Button(html));
        Assert.Matches("<option[^>]*selected[^>]*>Cork<", html);

        string checkout = Regex.Match(html, "name=\"CheckoutId\" value=\"([^\"]+)\"").Groups[1].Value;
        Dictionary<string, string> form = new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html), ["CheckoutId"] = checkout, ["Fingerprint"] = "F1", ["Name"] = "Al",
            ["County"] = "Kerry", ["Reference"] = "PO 7"
        };
        api.Respond = request => request.RequestUri!.AbsolutePath == "/api/v1/checkout"
            ? throw new InvalidOperationException("An unconfirmed order must not reach the API.")
            : null;
        html = await SendAsync();
        Assert.Contains("<details class=\"prompt\" open", html);
        Assert.Contains("id=\"ConfirmOrder-error\"", html);
        Assert.Contains("aria-describedby=\"ConfirmOrder-error\"", html);
        Assert.Contains("Confirm that you agree to pay for this order.", html);
        Assert.Contains($"value=\"{checkout}\"", html);
        Assert.Contains("value=\"F1\"", html);
        Assert.Contains("value=\"PO 7\"", html);
        Assert.Contains("value=\"Al\"", html);

        api.Respond = null;
        form["ConfirmOrder"] = "true";
        api.Responses["/api/v1/checkout"] = (HttpStatusCode.Conflict, "");
        api.Responses["/api/v1/checkout/review"] = (HttpStatusCode.OK, ReviewJson("null", "null", "F2"));
        html = await SendAsync();
        Assert.Contains("Nothing was ordered, because something changed", html);
        Assert.Contains("value=\"F2\"", html);
        Assert.Contains("value=\"PO 7\"", html);
        Assert.Contains($"value=\"{checkout}\"", html);
        Assert.Matches("<option[^>]*selected[^>]*>Kerry<", html);

        api.Responses["/api/v1/checkout"] = (HttpStatusCode.BadRequest, """{"errors":{"phone":["Enter a phone number."]}}""");
        Assert.Contains("Enter a phone number.", await SendAsync());
        api.Responses["/api/v1/checkout"] = (HttpStatusCode.ServiceUnavailable, "");
        Assert.Contains("You won't order twice.", await SendAsync());

        api.Responses["/api/v1/checkout"] = (HttpStatusCode.NoContent, "");
        using var placed = await SendFormAsync(client, cookies, "/checkout", form);
        Assert.Equal($"/checkout/placed/{checkout}", placed.Headers.Location!.ToString());
        api.Responses[$"/api/v1/orders/checkouts/{checkout}"] = (HttpStatusCode.OK, $"[{SummaryJson(isYours: true)}]");
        html = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, placed.Headers.Location.ToString()));
        Assert.Contains("Your order is placed", html);
        Assert.Contains("Order 10001 from Farm", html);
        Assert.Contains($"/orders/{OrderId}", html);

        async Task<string> SendAsync()
        {
            using var response = await SendFormAsync(client, cookies, "/checkout", form);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Should_ReopenOrCopyAnExpiredCart()
    {
        const string expired = "\"changedAtUtc\":\"2026-07-01T12:00:00+00:00\",\"isExpired\":true";
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        Show($"{expired},\"canReopen\":true,");
        string html = await GetAsync("/cart");
        foreach (string text in new[] { "Your cart expired", "1 July", "Carrots, 5 × box", ">Reopen my cart</button>" })
            Assert.Contains(text, html);
        Assert.DoesNotContain("Go to checkout", html);
        Dictionary<string, string> form = new() { ["__RequestVerificationToken"] = ExtractToken(html) };

        // It became too old in the meantime, so the page offers a copy.
        api.Responses["/api/v1/cart/reopening"] = (HttpStatusCode.Conflict, "");
        Show($"{expired},");
        using (var late = await SendFormAsync(client, cookies, "/cart?handler=Reopen", form))
            Assert.Contains(">Copy into a new cart</button>", await late.Content.ReadAsStringAsync());
        api.Responses["/api/v1/cart/repair"] =
            (HttpStatusCode.OK, """{"count":1,"leftOut":["Old jam"],"changed":[{"name":"Bread","wanted":9,"quantity":3}]}""");
        Show("");
        Assert.Equal("/cart", await LocationAsync("/cart?handler=Copy"));
        html = await GetAsync("/cart");
        Assert.Contains("You can't buy now: Old jam.", html);
        Assert.Contains("Bread (3 instead of 9)", html);

        api.Responses["/api/v1/cart/reopening"] = (HttpStatusCode.NoContent, "");
        Assert.Equal("/cart/changes", await LocationAsync("/cart?handler=Reopen"));
        html = await GetAsync("/cart/changes");
        foreach (string text in new[]
                 {
                     "Old jam: not for sale any more", "Bread: you want 9, but only 3 left", "Carrots: €8.00 per box, was €7.50", "Go to my cart"
                 })
            Assert.Contains(text, html);
        api.Responses["/api/v1/cart"] = (HttpStatusCode.OK, """{"total":0,"sellers":[]}""");
        using var unchanged = await client.GetAsync("/cart/changes");
        Assert.Equal("/cart", unchanged.Headers.Location!.ToString());

        void Show(string state) => api.Responses["/api/v1/cart"] = (HttpStatusCode.OK, CartJson.Replace("{\"total\"", $"{{{state}\"total\""));

        async Task<string> GetAsync(string url) =>
            WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, url));

        async Task<string> LocationAsync(string url)
        {
            using var response = await SendFormAsync(client, cookies, url, form);
            return response.Headers.Location!.ToString();
        }
    }

    [Fact]
    public async Task Should_AskBeforeItCopiesAnOrderIntoTheCart()
    {
        string copy = $"/api/v1/cart/orders/{OrderId}";
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        Show(isYours: false);
        using (var theirs = await client.GetAsync($"/orders/{OrderId}/again"))
            Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Show(isYours: true);
        Assert.Contains($"/orders/{OrderId}/again", await client.GetStringAsync($"/orders/{OrderId}"));
        string html = WebUtility.HtmlDecode(
            await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/orders/{OrderId}/again"));
        Assert.Contains("Carrots, 2 × box", html);
        Assert.Contains("No, back to my orders", html);
        Dictionary<string, string> form = new() { ["__RequestVerificationToken"] = ExtractToken(html) };
        api.Responses[copy] = (HttpStatusCode.ServiceUnavailable, "");
        using (var failed = await SendFormAsync(client, cookies, $"/orders/{OrderId}/again", form))
            Assert.Contains("Nothing is added twice.", await failed.Content.ReadAsStringAsync());
        api.Responses[copy] = (HttpStatusCode.OK, """{"count":0,"leftOut":["Carrots"],"changed":[]}""");
        using (var done = await SendFormAsync(client, cookies, $"/orders/{OrderId}/again", form))
            Assert.Equal("/cart", done.Headers.Location!.ToString());
        api.Responses["/api/v1/cart"] = (HttpStatusCode.OK, """{"total":0,"sellers":[]}""");
        html = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/cart"));
        Assert.Contains("Nothing was copied. You can't buy now: Carrots.", html);
        Assert.DoesNotContain("The products are in your cart", html);

        void Show(bool isYours) => api.Responses[$"/api/v1/orders/{OrderId}"] = (HttpStatusCode.OK, $$$"""
            {"id":"{{{OrderId}}}","number":10001,"isYours":{{{(isYours ? "true" : "false")}}},"status":"Completed","steps":[],
            "placedAtUtc":"2026-07-01T12:00:00+00:00","seller":{"name":"Farm"},"buyer":{"name":"Shop"},"term":"Net30","vats":[],
            "lines":[{"name":"Carrots","sku":"C","unit":"box","quantity":2}],
            "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-31","status":"Paid"}}
            """);
    }

    [Theory]
    [InlineData("\"ShortStock\"", "\"Lines\"", "You want 5, but only 3 left.")]
    [InlineData("null", "\"OnHold\"", "This seller put your account on hold")]
    [InlineData("null", "\"NotForPrivateCustomers\"", "doesn't take orders from private customers yet")]
    [InlineData("null", "\"CountyNeeded\"", "Fill in the address above")]
    [InlineData("null", "\"NoDelivery\"", "doesn't deliver to Cork. They deliver to: Cork, Kerry.")]
    [InlineData("null", "\"OverCreditLimit\"", "You have €12.30 left.")]
    public async Task Should_SayWhyTheBuyerCannotOrder(string lineProblem, string problem, string message)
    {
        using var api = CheckoutApi();
        api.Responses["/api/v1/checkout/review"] = (HttpStatusCode.OK, ReviewJson(lineProblem, problem, null));
        api.Responses["/api/v1/cart/repair"] = (HttpStatusCode.OK, """{"count":1,"leftOut":[],"changed":[{"name":"Bread","wanted":5,"quantity":3}]}""");
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/checkout"));
        Assert.Contains(message, html);
        Assert.Contains("disabled", Button(html));
        Assert.Equal(problem == "\"Lines\"", html.Contains(">Fix my cart</button>"));

        using var repaired = await SendFormAsync(client, cookies, "/checkout?handler=Repair",
            new() { ["__RequestVerificationToken"] = ExtractToken(html) });
        Assert.Equal("/cart", repaired.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ShowTheOrderAndInvoiceToBothSides(bool isYours)
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                [$"/api/v1/orders/{OrderId}"] = (HttpStatusCode.OK, $$$"""
                    {"id":"{{{OrderId}}}","number":10001,"isYours":{{{(isYours ? "true" : "false")}}},"status":"Placed","steps":[],
                    "placedAtUtc":"2026-07-01T12:00:00+00:00","buyerId":{{{(isYours ? "null" : $"\"{MemberId}\"")}}},
                    "seller":{"name":"Farm","addressLine1":"1 Lane","town":"Cobh, Co. Cork","vatNumber":"IE1234567T","email":"farm@example.ie"},
                    "buyer":{"name":"Shop","addressLine1":"2 Street","town":"Tralee, Co. Kerry","vatNumber":"IE7654321T"},
                    "deliverTo":{"name":"Bob","phone":"021 123 4567","line1":"3 Quay","town":"Tralee","county":"Kerry"},
                    "reference":"PO 7","wishedOn":"2026-07-09","term":"Net30","pricesIncludeVat":false,"goods":40,"deliveryFee":7.5,
                    "net":46.1,"vat":10.6,"total":56.7,"vats":[{"rate":23,"net":46.1,"amount":10.6}],
                    "lines":[{"name":"Carrots","sku":"C-1","unit":"box","quantity":5,"unitPrice":8,"vatRate":23,"total":40}],
                    "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-31","status":"Unpaid"}}
                    """)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = WebUtility.HtmlDecode(await client.GetStringAsync($"/orders/{OrderId}"));
        foreach (string text in new[]
                 {
                     "Order 10001", "Invoice INV-000012", "Unpaid", "31 July 2026", "VAT number IE1234567T", "VAT number IE7654321T",
                     "Bob, 3 Quay, Tralee, Co. Kerry", "PO 7", "9 July 2026", "VAT at 23% on €46.10", "€6.10", "€56.70"
                 })
            Assert.Contains(text, html);
        Assert.Equal(!isYours, html.Contains($"/buyers/{MemberId}"));
        Assert.Contains("class=\"table-scroll\" tabindex=\"0\" role=\"region\" aria-label=\"Invoice items\"", html);
        Assert.Contains(isYours ? "You ordered this from Farm." : "Shop ordered this from you.", html);
        Assert.Contains(isYours ? "Ask the seller how they would like to be paid." : "This invoice doesn't say how to pay you.", html);

        string download = Regex.Match(html, "href=\"([^\"]*)\"[^>]*>Download the invoice").Groups[1].Value;
        api.Responses[$"/api/v1/orders/{OrderId}/invoice"] = (HttpStatusCode.OK, "%PDF");
        using HttpResponseMessage invoice = await client.GetAsync(download);
        Assert.Equal("application/pdf", invoice.Content.Headers.ContentType?.MediaType);
        Assert.Equal("%PDF", await invoice.Content.ReadAsStringAsync());
        api.Responses[$"/api/v1/orders/{OrderId}/invoice"] = (HttpStatusCode.ServiceUnavailable, "");
        Assert.Contains("Order 10001", await client.GetStringAsync(download));

        using HttpResponseMessage missing = await client.GetAsync($"/orders/{MemberId}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Should_LetTheSellerPrepareSendAndDeliverOrCancel()
    {
        string path = $"/api/v1/orders/{OrderId}", status = path + "/status";
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await ShowAsync("Placed");
        Assert.Contains(">Start preparing</button>", html);
        Assert.Contains("Cancel this order", html);
        Assert.DoesNotContain("Expected delivery date", html);
        Dictionary<string, string> form = new() { ["__RequestVerificationToken"] = ExtractToken(html) };
        api.Responses[status] = (HttpStatusCode.NoContent, "");
        using (var prepared = await SendFormAsync(client, cookies, $"/orders/{OrderId}?handler=Prepare", form))
            Assert.Equal($"/orders/{OrderId}", prepared.Headers.Location!.ToString());

        html = await ShowAsync("Processing");
        Assert.Contains("The buyer knows that you are preparing the order.", html);
        Assert.Contains("Expected delivery date", html);
        api.Responses[status] = (HttpStatusCode.BadRequest, """{"errors":{"expectedOn":["Choose a date."],"reason":["Say why."]}}""");
        form["Courier"] = "An Post";
        // Enter in a field sends the form without the tick. The API would have refused the date.
        html = await RefusedAsync("Send");
        Assert.DoesNotContain("Choose a date.", html);
        Assert.Contains("id=\"ConfirmSending-error\" class=\"field-validation-error\">Confirm that you understand", html);
        Assert.Matches("<details class=\"prompt\" open=\"open\">\\s*<summary[^>]*>Mark as sent</summary>", html);
        string tick = Regex.Match(html, "<input[^>]*id=\"ConfirmSending\"[^>]*>").Value;
        Assert.Contains("aria-invalid=\"true\"", tick);
        Assert.Contains("aria-describedby=\"ConfirmSending-error\"", tick);
        Assert.Contains("value=\"An Post\"", html);
        form["ConfirmSending"] = "true";
        html = await RefusedAsync("Send");
        Assert.Contains("Choose a date.", html);
        Assert.Contains("value=\"An Post\"", html);
        Assert.Contains("Say why.", await RefusedAsync("Cancel"));
        api.Responses[status] = (HttpStatusCode.Conflict, "");
        Assert.Contains("The order changed in the meantime.", await RefusedAsync("Deliver"));

        html = await ShowAsync("Dispatched", "\"expectedOn\":\"2026-07-09\",\"courier\":\"DPD\",\"tracking\":\"AB1\",");
        Assert.Contains(">Mark as delivered</summary>", html);
        Assert.Contains(">Confirm delivery</button>", html);
        Assert.Contains($"action=\"/orders/{OrderId}?handler=Deliver\"", html);
        Assert.Contains("value=\"2026-07-09\"", html);
        Assert.Contains("value=\"AB1\"", html);
        Assert.Contains(">Save the change</button>", html);
        Assert.Contains("<input type=\"hidden\" name=\"ConfirmSending\" value=\"true\" />", html);
        Assert.DoesNotContain("Cancel this order", html);

        html = await ShowAsync("Cancelled", "\"cancelReason\":\"Frost\",", "Void");
        Assert.Contains("Frost", html);
        Assert.Contains("This invoice is void", html);
        Assert.DoesNotContain("How to pay", html);
        Assert.DoesNotContain("Your next step", html);

        async Task<string> ShowAsync(string state, string more = "", string invoice = "Unpaid")
        {
            api.Responses[path] = (HttpStatusCode.OK, $$$"""
                {"id":"{{{OrderId}}}","number":10001,"isYours":false,"status":"{{{state}}}",{{{more}}}
                "steps":[{"status":"Processing","atUtc":"2026-07-02T12:00:00+00:00"}],"placedAtUtc":"2026-07-01T12:00:00+00:00",
                "seller":{"name":"Farm"},"buyer":{"name":"Shop"},"deliverTo":{"name":"Bob","line1":"3 Quay","town":"Tralee","county":"Kerry"},
                "term":"Net30","pricesIncludeVat":false,"goods":40,"deliveryFee":0,"net":40,"vat":0,"total":40,"vats":[],"lines":[],
                "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-31","status":"{{{invoice}}}"}}
                """);
            return WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/orders/{OrderId}"));
        }

        async Task<string> RefusedAsync(string handler)
        {
            using var response = await SendFormAsync(client, cookies, $"/orders/{OrderId}?handler={handler}", form);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Should_LetTheSellerRecordAndUndoPayments_And_GiveCreditNotes()
    {
        string path = $"/api/v1/orders/{OrderId}", payment = $"{path}/payments/{MemberId}";
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = await ShowAsync(isYours: false);
        Assert.Contains("<summary class=\"btn btn-secondary\">Undo this payment<span class=\"sr-only\"> of €10.00</span></summary>", html);
        Assert.DoesNotContain("aria-label=\"Undo the payment", html);
        foreach (string text in new[]
                 {
                     "Partly paid", "Left to pay", "€30.00 is left to pay.", "€10.00</strong>", "Your notes: Mine", "Undo this payment",
                     "€5.00</strong>", "Frost", "CN-000003", ">Record the payment</button>", "Give a credit note"
                 })
            Assert.Contains(text, html);

        Dictionary<string, string> form = new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html), ["PaymentId"] = MemberId, ["UndoId"] = MemberId, ["NoteId"] = MemberId,
            ["Amount"] = "31", ["PaidOn"] = "2026-07-02", ["Reference"] = "T-9"
        };
        api.Responses[payment] = (HttpStatusCode.BadRequest, """{"errors":{"amount":["That is too much."]}}""");
        html = await RefusedAsync("Pay");
        Assert.Contains("That is too much.", html);
        Assert.Contains("value=\"T-9\"", html);
        Assert.Contains($"value=\"{MemberId}\"", Regex.Match(html, "<input[^>]*name=\"PaymentId\"[^>]*>").Value);
        api.Responses[payment] = (HttpStatusCode.Conflict, "");
        html = await RefusedAsync("Pay");
        Assert.Contains("The order changed in the meantime.", html);
        Assert.DoesNotContain(MemberId, Regex.Match(html, "<input[^>]*name=\"PaymentId\"[^>]*>").Value);
        api.Responses[payment] = (HttpStatusCode.NoContent, "");
        using (var saved = await SendFormAsync(client, cookies, $"/orders/{OrderId}?handler=Pay", form))
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        form["Amount"] = "lots";
        Assert.Contains("lots", await RefusedAsync("Pay"));
        form["Amount"] = "";
        api.Responses[$"{payment}/undoing"] = (HttpStatusCode.BadRequest, """{"errors":{"undoReason":["Say why you undo it."]}}""");
        Assert.Contains("Say why you undo it.", await RefusedAsync("Undo"));
        api.Responses[$"{path}/credit-notes/{MemberId}"] =
            (HttpStatusCode.BadRequest, """{"errors":{"creditReason":["Say what it is for."]}}""");
        form["CreditAmount"] = "3";
        Assert.Contains("Say what it is for.", await RefusedAsync("Credit"));

        html = await ShowAsync(isYours: true);
        Assert.Contains("€10.00</strong>", html);
        Assert.DoesNotContain("Undo this payment", html);
        Assert.DoesNotContain("Record a payment", html);
        Assert.DoesNotContain("Give a credit note", html);
        api.Responses[$"{path}/credit-notes/{MemberId}"] = (HttpStatusCode.OK, "%PDF");
        Assert.Equal("%PDF", await SendWithCookiesAsync(
            client, cookies, HttpMethod.Get, $"/orders/{OrderId}?handler=CreditNote&noteId={MemberId}"));

        async Task<string> ShowAsync(bool isYours)
        {
            string seller = isYours ? "false" : "true", notes = isYours ? "null" : "\"Mine\"";
            api.Responses[path] = (HttpStatusCode.OK, $$$"""
                {"id":"{{{OrderId}}}","number":10001,"isYours":{{{(isYours ? "true" : "false")}}},"status":"Delivered","steps":[],
                "placedAtUtc":"2026-07-01T12:00:00+00:00","seller":{"name":"Farm"},"buyer":{"name":"Shop"},"term":"Net30",
                "pricesIncludeVat":false,"goods":45,"deliveryFee":0,"net":45,"vat":0,"total":45,"vats":[],"lines":[],
                "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-31","status":"PartlyPaid","paid":10,"credited":5,"balance":30},
                "payments":[{"id":"{{{MemberId}}}","amount":10,"paidOn":"2026-07-02","method":"BankTransfer","reference":"T-1",
                "notes":{{{notes}}},"recordedAtUtc":"2026-07-02T12:00:00+00:00","undoneAtUtc":null,"undoReason":null,"canUndo":{{{seller}}}}],
                "creditNotes":[{"id":"{{{MemberId}}}","number":3,"issuedOn":"2026-07-02","total":5,"reason":"Frost"}]}
                """);
            return WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/orders/{OrderId}"));
        }

        async Task<string> RefusedAsync(string handler)
        {
            using var response = await SendFormAsync(client, cookies, $"/orders/{OrderId}?handler={handler}", form);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Should_LetBothSidesRateAnOrder_And_ShowRatingsWithoutAName()
    {
        string path = $"/api/v1/orders/{OrderId}", rating = $"{path}/ratings/{MemberId}";
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        Show(isYours: true, "\"rateUntil\":\"2026-07-31\",\"canRate\":true");
        string html = await GetAsync();
        Assert.Contains("How was it with Farm?", html);
        Assert.Contains("until 31 July 2026", html);
        Assert.Contains("value=\"Goods\"", html);
        Assert.DoesNotContain("value=\"Payment\"", html);
        Assert.DoesNotContain("Rated by sellers", html);

        Dictionary<string, string> form = new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html), ["RatingId"] = MemberId, ["Stars"] = "2", ["Text"] = "Soft", ["Topics"] = "Goods"
        };
        api.Responses[rating] = (HttpStatusCode.BadRequest, """{"errors":{"text":["Write less."]}}""");
        // Without the tick, nothing reaches the API, which would have refused the text.
        html = await PostAsync(HttpStatusCode.OK);
        Assert.DoesNotContain("Write less.", html);
        Assert.Contains("id=\"ConfirmRating-error\" class=\"field-validation-error\">Confirm that you understand", html);
        Assert.Matches("<details class=\"prompt\" open=\"open\">\\s*<summary[^>]*>Publish rating</summary>", html);
        Assert.Contains("Soft</textarea>", html);
        form["ConfirmRating"] = "true";
        html = await PostAsync(HttpStatusCode.OK);
        Assert.Contains("Write less.", html);
        Assert.Contains("Soft</textarea>", html);
        Assert.Matches("<input[^>]*value=\"Goods\"[^>]*checked", html);
        Assert.Matches("<option[^>]*selected=\"selected\"[^>]*value=\"2\"|<option[^>]*value=\"2\"[^>]*selected|<option selected=\"selected\" value=\"2\"", html);
        api.Responses[rating] = (HttpStatusCode.NoContent, "");
        await PostAsync(HttpStatusCode.Redirect);

        Show(isYours: false, """
            "rateUntil":"2026-07-31","rating":{"stars":4,"text":"Kind","topics":["Payment"],"isRemoved":true},"buyerRating":{"count":1,"average":4}
            """);
        html = await GetAsync();
        foreach (string text in new[] { "Your rating of Shop", "4 out of 5</strong>", "· Payment", "Kind", "A moderator removed it", "Rated by sellers: 4.0 out of 5 (1 rating)" })
            Assert.Contains(text, html);
        Show(isYours: true, "\"rateUntil\":\"2026-07-31\"");
        Assert.Contains("This order could be rated until 31 July 2026.", await GetAsync());

        string seller = $"/api/v1/catalogue/sellers/{MemberId}/Retailer", ratings = $$$"""
            {"summary":{"count":12,"average":4.5},"hasMore":true,
            "ratings":[{"id":"{{{OrderId}}}","stars":5,"text":"Fresh <b>","topics":["Goods","Delivery"],"by":"Customer","month":"2026-07-01"}]}
            """;
        api.Responses[seller] = (HttpStatusCode.OK, $$$"""
            {"business":{"id":"{{{MemberId}}}","role":"Retailer","name":"Shop","contactEmail":"a@example.ie","addressLine1":"Main Street",
            "place":"Cork","joinedAtUtc":"2026-06-01T12:00:00+00:00"},"collection":true,"fees":{},"rating":{"count":12,"average":4.5}}
            """);
        api.Responses[$"{seller}/ratings"] = (HttpStatusCode.OK, ratings);
        html = await client.GetStringAsync($"/catalogue/sellers/{MemberId}/Retailer");
        foreach (string text in new[]
                 {
                     "4.5 out of 5 (12 ratings)", "5 out of 5</strong>", "Quality of the products, Delivery or collection", "Fresh &lt;b&gt;",
                     "A customer, July 2026", $"/reports/new?type=Rating&amp;about={OrderId}", "pageNumber=2#ratings"
                 })
            Assert.Contains(text, html);
        html = await client.GetStringAsync($"/reports/new?type=Rating&about={OrderId}");
        Assert.Contains("we can't tell you who wrote it", WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("Go back without reporting", html);

        Task<string> GetAsync() => SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/orders/{OrderId}");

        async Task<string> PostAsync(HttpStatusCode expected)
        {
            using HttpResponseMessage response = await SendFormAsync(client, cookies, $"/orders/{OrderId}?handler=Rate", form);
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        void Show(bool isYours, string more) => api.Responses[path] = (HttpStatusCode.OK, $$$"""
            {"id":"{{{OrderId}}}","number":10001,"isYours":{{{(isYours ? "true" : "false")}}},"status":"Completed","steps":[],
            "placedAtUtc":"2026-07-01T12:00:00+00:00","seller":{"name":"Farm"},"buyer":{"name":"Shop"},"term":"DueOnReceipt",
            "pricesIncludeVat":true,"goods":45,"deliveryFee":0,"net":45,"vat":0,"total":45,"vats":[],"lines":[],
            "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-01","status":"Paid","balance":0},{{{more}}}}
            """);
    }

    [Fact]
    public async Task Should_LetTheBuyerDisputeAnOrder_And_ChangeTheirMind()
    {
        string path = $"/api/v1/orders/{OrderId}", message = $"{path}/dispute/messages/{MemberId}",
            withdrawal = $"{path}/withdrawals/{MemberId}";
        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        Show(isYours: true, "\"canConfirm\":true,\"canDispute\":true,\"canWithdraw\":true,\"answerUntil\":\"2026-07-15\"");
        string html = await GetAsync($"/orders/{OrderId}");
        foreach (string text in new[]
                 {
                     "You can answer until 15 July 2026", ">Yes, it arrived and is fine</summary>", ">Tell the seller</button>",
                     ">Confirm receipt and complete order</button>", $"action=\"/orders/{OrderId}?handler=Received\"",
                     "Withdraw from contract here", "You can do it until 15 July 2026"
                 })
            Assert.Contains(text, html);

        Dictionary<string, string> form = new()
        {
            ["__RequestVerificationToken"] = ExtractToken(html), ["MessageId"] = MemberId, ["Message"] = "Frozen", ["WithdrawalId"] = MemberId
        };
        api.Responses[message] = (HttpStatusCode.BadRequest, """{"errors":{"message":["Write less."]}}""");
        html = await PostAsync($"/orders/{OrderId}?handler=Write", HttpStatusCode.OK);
        Assert.Contains("Write less.", html);
        Assert.Contains("Frozen</textarea>", html);
        Assert.Contains($"value=\"{MemberId}\"", Regex.Match(html, "<input[^>]*name=\"MessageId\"[^>]*>").Value);
        foreach ((string handler, string endpoint) in new[]
                 {
                     ("Write", message), ("Received", $"{path}/receipt"), ("Settled", $"{path}/dispute/closing")
                 })
        {
            api.Responses[endpoint] = (HttpStatusCode.NoContent, "");
            await PostAsync($"/orders/{OrderId}?handler={handler}", HttpStatusCode.Redirect);
        }

        const string dispute = """
            "dispute":{"openedAtUtc":"2026-07-02T12:00:00+00:00","closedAtUtc":null,"isClosedByBuyer":false,"closesOn":"2026-08-01",
            "messages":[{"isYours":false,"text":"Two are missing","sentAtUtc":"2026-07-02T12:00:00+00:00"}]},
            "withdrawals":[{"atUtc":"2026-07-03T12:00:00+00:00","settleBy":"2026-07-17"}]
            """;
        Show(isYours: false, dispute);
        html = await GetAsync($"/orders/{OrderId}");
        foreach (string text in new[]
                 {
                     "The buyer said that something is wrong", "Shop</strong>", "Two are missing", "closes by itself on 1 August 2026",
                     "Write to Shop", "You can give a credit note", "pay it back by 17 July 2026", "Paused while there is a dispute"
                 })
            Assert.Contains(text, html);
        Assert.DoesNotContain("Close the dispute", html);
        Assert.DoesNotContain("Withdraw from contract here", html);
        using (var refused = await client.GetAsync($"/orders/{OrderId}/withdraw"))
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);

        Show(isYours: true, "\"canWithdraw\":true");
        html = await GetAsync($"/orders/{OrderId}/withdraw");
        Assert.Contains(">Confirm withdrawal</button>", html);
        Assert.Matches("<input[^>]*id=\"line-1\"[^>]*disabled", html);
        Assert.DoesNotMatch("<input[^>]*id=\"line-0\"[^>]*disabled", html);
        api.Responses[withdrawal] = (HttpStatusCode.BadRequest, """{"errors":{"positions":["Choose a product."]}}""");
        html = await PostAsync($"/orders/{OrderId}/withdraw", HttpStatusCode.OK);
        AssertFieldError(html, "Positions", "Positions-error", 2);
        Assert.Single(Regex.Matches(html, "Choose a product\\."));
        Assert.Contains("Correct the fields below and try again.", html);
        form["Positions"] = "0";
        api.Responses[withdrawal] = (HttpStatusCode.ServiceUnavailable, "");
        html = await PostAsync($"/orders/{OrderId}/withdraw", HttpStatusCode.OK);
        Assert.Contains("It counts only once.", html);
        Assert.Matches("<input[^>]*id=\"line-0\"[^>]*checked", html);
        Assert.Contains(MemberId, html);
        api.Responses[withdrawal] = (HttpStatusCode.Conflict, "");
        html = await PostAsync($"/orders/{OrderId}/withdraw", HttpStatusCode.OK);
        Assert.Contains("The order changed in the meantime.", html);
        Assert.DoesNotContain(MemberId, Regex.Match(html, "<input[^>]*name=\"WithdrawalId\"[^>]*>").Value);
        api.Responses[withdrawal] = (HttpStatusCode.NoContent, "");
        await PostAsync($"/orders/{OrderId}/withdraw", HttpStatusCode.Redirect);

        void Show(bool isYours, string more) => api.Responses[path] = (HttpStatusCode.OK, $$$"""
            {"id":"{{{OrderId}}}","number":10001,"isYours":{{{(isYours ? "true" : "false")}}},"status":"Delivered","steps":[],
            "placedAtUtc":"2026-07-01T12:00:00+00:00","seller":{"name":"Farm"},"buyer":{"name":"Shop"},"term":"DueOnReceipt",
            "pricesIncludeVat":true,"goods":45,"deliveryFee":0,"net":45,"vat":0,"total":45,"vats":[],
            "lines":[{"position":0,"name":"Carrots","sku":"C","unit":"box","quantity":1,"unitPrice":20,"total":20,"canWithdraw":true},
            {"position":1,"name":"Cake","sku":"K","unit":"box","quantity":1,"unitPrice":25,"total":25,"isFinalSale":true}],
            "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-01","status":"Unpaid","balance":45,"isDisputed":true},{{{more}}}}
            """);

        async Task<string> GetAsync(string url) =>
            WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, url));

        async Task<string> PostAsync(string url, HttpStatusCode expected)
        {
            using var response = await SendFormAsync(client, cookies, url, form);
            Assert.Equal(expected, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Should_ListOrders_And_KeepTheFiltersOnTheNextPage()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/orders"] = (HttpStatusCode.OK, $$"""{"orders":[{{SummaryJson(isYours: false)}}],"hasMore":true,"invoiceCounts":[{"status":"Overdue","count":7}]}""")
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        string html = WebUtility.HtmlDecode(await client.GetStringAsync("/orders/received?Search=Farm&Status=Placed&From=2026-07-01"));
        foreach (string text in new[] { "10001", "€47.50", "Unpaid", "Overdue (7)", $"/orders/{OrderId}?handler=Invoice", ">My orders</a>" })
            Assert.Contains(text, html);
        Assert.Contains("/orders/received?Search=Farm&Status=Placed&From=2026-07-01&Number=2", html);
        Assert.Contains("class=\"table-scroll\" tabindex=\"0\" role=\"region\" aria-label=\"Orders received\"", html);
        Assert.Contains("class=\"table-scroll\" tabindex=\"0\" role=\"region\" aria-label=\"My orders\"", await client.GetStringAsync("/orders"));
        Assert.Contains("Check the filters above.", await client.GetStringAsync("/orders?Status=Nonsense"));
        api.Responses["/api/v1/orders"] = (HttpStatusCode.OK, """{"orders":[],"hasMore":false}""");
        Assert.Contains("You haven't ordered anything yet.", WebUtility.HtmlDecode(await client.GetStringAsync("/orders")));
        Assert.Contains("No orders match these filters.", await client.GetStringAsync("/orders?Search=x"));
    }

    private static string SummaryJson(bool isYours) => $$"""
        {"id":"{{OrderId}}","number":10001,"isYours":{{(isYours ? "true" : "false")}},"otherName":"Farm","total":47.5,
        "placedAtUtc":"2026-07-01T12:00:00+00:00","status":"Placed","invoiceStatus":"Unpaid","dueOn":"2026-07-15"}
        """;

    private static string Button(string html) =>
        Regex.Match(html, "<button[^>]*>Place order with obligation to pay</button>").Value;

    private const string BuyerJson = $$"""
        {"id":"{{ProductId}}","name":"Bobby","term":"Net7","limitChoice":"Own","creditLimit":250.5,"status":"OnHold"}
        """;

    [Fact]
    public async Task Should_LetASellerSetTermsForEveryoneAndForOneBuyer()
    {
        string buyer = $"/api/v1/credit/buyers/{ProductId}";
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/credit"] = (HttpStatusCode.OK, $$"""
                    {"businessTerm":"Net30","privateTerm":"DueOnReceipt","paymentInstructions":"IBAN IE29","buyers":[{{BuyerJson}}],"hasMore":true}
                    """),
                [buyer] = (HttpStatusCode.OK, BuyerJson)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();
        string html = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/buyers"));
        Assert.Contains("class=\"table-scroll\" tabindex=\"0\" role=\"region\" aria-labelledby=\"buyers-heading\"", html);
        Assert.Contains("id=\"buyers-heading\">Your buyers</h2>", html);
        foreach (string text in new[] { "Bobby", "Within 7 days", "€250.50", "On hold", ">Customers</a>", "/buyers?number=2", "IBAN IE29" })
            Assert.Contains(text, html, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("<option[^>]*selected=\"selected\"[^>]*>Within 30 days", html);
        Assert.Matches("<option[^>]*selected=\"selected\"[^>]*>Due on receipt", html);

        string token = ExtractToken(html);
        using var refused = await SendFormAsync(client, cookies, "/buyers", new()
        {
            ["__RequestVerificationToken"] = token, ["BusinessTerm"] = "Net14", ["PrivateTerm"] = "Net7", ["CreditLimit"] = "-1"
        });
        Assert.Contains("Enter an amount in euro of 0 or more.", await refused.Content.ReadAsStringAsync());
        api.Responses["/api/v1/credit"] = (HttpStatusCode.NoContent, "");
        using var saved = await SendFormAsync(client, cookies, "/buyers", new()
        {
            ["__RequestVerificationToken"] = token, ["BusinessTerm"] = "Net14", ["PrivateTerm"] = "Net7", ["CreditLimit"] = ""
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        html = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/buyers/{ProductId}");
        Assert.Matches("<input[^>]*value=\"OnHold\"[^>]*checked=\"checked\"", html);
        Assert.Matches("<input[^>]*value=\"Own\"[^>]*checked=\"checked\"", html);
        var radios = Regex.Matches(html, "<input[^>]*type=\"radio\"[^>]*>");
        Assert.Equal(6, radios.Count);
        Assert.Equal(6, radios.Select(r => Regex.Match(r.Value, " id=\"([^\"]+)\"").Groups[1].Value).Distinct().Count());
        Assert.Contains("value=\"250.5", html);
        Dictionary<string, string> form = new()
        {
            ["__RequestVerificationToken"] = token, ["Term"] = "", ["LimitChoice"] = "Own", ["CreditLimit"] = "",
            ["Status"] = "Blocked"
        };
        api.Respond = request => request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == buyer
            ? (HttpStatusCode.OK, BuyerJson)
            : null;
        api.Responses[buyer] = (HttpStatusCode.BadRequest, """{"errors":{"CreditLimit":["Enter the credit limit for this buyer."]}}""");
        using var incomplete = await SendFormAsync(client, cookies, $"/buyers/{ProductId}", form);
        Assert.Equal(HttpStatusCode.OK, incomplete.StatusCode);
        AssertFieldError(await incomplete.Content.ReadAsStringAsync(), "CreditLimit", "CreditLimit-error");
        api.Responses[buyer] = (HttpStatusCode.NoContent, "");
        using var changed = await SendFormAsync(client, cookies, $"/buyers/{ProductId}", form);
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
    }

    [Fact]
    public async Task Should_AnnounceValidationAlertAndReopenDisclosures_When_OrderDetailsFormsFailValidation()
    {
        const string defaultAlert = "<div class=\"alert alert-error\" role=\"alert\">Correct the fields below and try again.</div>";
        const string conflictAlert = "<div class=\"alert alert-error\" role=\"alert\">The order changed in the meantime. Here is how it stands now.</div>";
        string path = $"/api/v1/orders/{OrderId}";
        string messagePath = $"{path}/dispute/messages/{MemberId}";
        string ratingPath = $"{path}/ratings/{MemberId}";
        string statusPath = $"{path}/status";
        string paymentPath = $"{path}/payments/{MemberId}";
        string creditNotePath = $"{path}/credit-notes/{MemberId}";

        using var api = new StubApi { Responses = { ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson) } };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        // Buyer order: dispute and rating forms.
        api.Responses[path] = (HttpStatusCode.OK, $$$"""
            {"id":"{{{OrderId}}}","number":10001,"isYours":true,"status":"Delivered","steps":[],
            "placedAtUtc":"2026-07-01T12:00:00+00:00","seller":{"name":"Farm"},"buyer":{"name":"Shop"},"term":"DueOnReceipt",
            "pricesIncludeVat":true,"goods":45,"deliveryFee":0,"net":45,"vat":0,"total":45,"vats":[],"lines":[],
            "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-01","status":"Unpaid","balance":45},
            "canConfirm":true,"canDispute":true,"canRate":true,"rateUntil":"2026-07-31"}
            """);
        string buyerHtml = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/orders/{OrderId}"));
        Assert.DoesNotContain("role=\"alert\"", buyerHtml);
        Assert.DoesNotMatch("<details class=\"prompt\" open=\"open\">", buyerHtml);
        string token = ExtractToken(buyerHtml);

        api.Responses[messagePath] = (HttpStatusCode.BadRequest, """{"errors":{"message":["Write a message."]}}""");
        string emptyMessageHtml = await PostOrderAsync("Write", new()
        {
            ["MessageId"] = MemberId, ["Message"] = ""
        });
        Assert.Contains(defaultAlert, emptyMessageHtml);
        Assert.Single(Regex.Matches(emptyMessageHtml, "role=\"alert\""));
        AssertDisclosureOpen(emptyMessageHtml, "Something is wrong", expectedOpen: true);
        Assert.Contains("Write a message.", emptyMessageHtml);

        api.Responses[ratingPath] = (HttpStatusCode.BadRequest, """{"errors":{"stars":["Choose from 1 to 5 stars."]}}""");
        string emptyStarsHtml = await PostOrderAsync("Rate", new()
        {
            ["RatingId"] = MemberId, ["Stars"] = "", ["ConfirmRating"] = "true"
        });
        Assert.Contains(defaultAlert, emptyStarsHtml);
        Assert.Single(Regex.Matches(emptyStarsHtml, "role=\"alert\""));
        AssertDisclosureOpen(emptyStarsHtml, "Something is wrong", expectedOpen: false);

        // Seller order: send, cancel, pay, undo, credit note, and conflict.
        api.Responses[path] = (HttpStatusCode.OK, $$$"""
            {"id":"{{{OrderId}}}","number":10001,"isYours":false,"status":"Processing","steps":[],
            "placedAtUtc":"2026-07-01T12:00:00+00:00","seller":{"name":"Farm"},"buyer":{"name":"Shop"},
            "deliverTo":{"name":"Bob","line1":"3 Quay","town":"Tralee","county":"Kerry"},"term":"Net30",
            "pricesIncludeVat":false,"goods":45,"deliveryFee":0,"net":45,"vat":0,"total":45,"vats":[],"lines":[],
            "invoice":{"number":12,"issuedOn":"2026-07-01","dueOn":"2026-07-31","status":"PartlyPaid","paid":10,"credited":5,"balance":30},
            "payments":[{"id":"{{{MemberId}}}","amount":10,"paidOn":"2026-07-02","method":"BankTransfer","reference":"T-1",
            "notes":null,"recordedAtUtc":"2026-07-02T12:00:00+00:00","undoneAtUtc":null,"undoReason":null,"canUndo":true},
            {"id":"{{{ProductId}}}","amount":5,"paidOn":"2026-07-02","method":"BankTransfer",
            "recordedAtUtc":"2026-07-02T12:01:00+00:00","canUndo":true}],
            "creditNotes":[]}
            """);
        string sellerHtml = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/orders/{OrderId}"));
        Assert.DoesNotContain("role=\"alert\"", sellerHtml);
        Assert.DoesNotMatch("<details class=\"prompt\" open=\"open\">", sellerHtml);

        api.Responses[statusPath] = (HttpStatusCode.BadRequest, """{"errors":{"expectedOn":["Choose a date."]}}""");
        string sendHtml = await PostOrderAsync("Send", new() { ["ExpectedOn"] = "", ["ConfirmSending"] = "true" });
        Assert.Contains(defaultAlert, sendHtml);
        Assert.Single(Regex.Matches(sendHtml, "role=\"alert\""));

        api.Responses[statusPath] = (HttpStatusCode.BadRequest, """{"errors":{"reason":["Tell the buyer why you cancel the order."]}}""");
        string cancelHtml = await PostOrderAsync("Cancel", new() { ["Reason"] = "" });
        Assert.Contains(defaultAlert, cancelHtml);
        AssertDisclosureOpen(cancelHtml, "Cancel this order", expectedOpen: true);

        string badPayHtml = await PostOrderAsync("Pay", new()
        {
            ["PaymentId"] = MemberId, ["Amount"] = "abc", ["PaidOn"] = "2026-07-02", ["Method"] = "BankTransfer"
        });
        Assert.Contains(defaultAlert, badPayHtml);
        AssertDisclosureOpen(badPayHtml, "Give a credit note", expectedOpen: false);

        api.Responses[$"{paymentPath}/undoing"] = (HttpStatusCode.BadRequest, """{"errors":{"undoReason":["Say why you undo this payment."]}}""");
        string undoHtml = await PostOrderAsync("Undo", new() { ["UndoId"] = MemberId, ["UndoReason"] = "" });
        Assert.Contains(defaultAlert, undoHtml);
        AssertFieldError(undoHtml, "UndoReason", $"undo-{MemberId}-error");
        Assert.Single(Regex.Matches(undoHtml, "aria-invalid=\"true\""));
        Assert.DoesNotContain($"undo-{ProductId}-error", undoHtml);
        AssertDisclosureOpen(undoHtml, "Undo this payment", expectedOpen: true);

        // Unparseable CreditAmount with empty CreditReason keeps both bound properties null.
        string badCreditHtml = await PostOrderAsync("Credit", new()
        {
            ["NoteId"] = MemberId, ["CreditAmount"] = "abc", ["CreditReason"] = ""
        });
        Assert.Contains(defaultAlert, badCreditHtml);
        AssertDisclosureOpen(badCreditHtml, "Give a credit note", expectedOpen: true);
        Match creditAmountError = Regex.Match(badCreditHtml, "<span[^>]*id=\"creditamount-error\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
        Assert.True(creditAmountError.Success);
        Assert.False(string.IsNullOrWhiteSpace(creditAmountError.Groups[1].Value));

        api.Responses[creditNotePath] = (HttpStatusCode.BadRequest, """{"errors":{"creditAmount":["Enter an amount."],"creditReason":["Tell the buyer what this is for."]}}""");
        string emptyCreditHtml = await PostOrderAsync("Credit", new()
        {
            ["NoteId"] = MemberId, ["CreditAmount"] = "", ["CreditReason"] = ""
        });
        Assert.Contains(defaultAlert, emptyCreditHtml);
        AssertDisclosureOpen(emptyCreditHtml, "Give a credit note", expectedOpen: true);

        api.Responses[paymentPath] = (HttpStatusCode.Conflict, "");
        string conflictHtml = await PostOrderAsync("Pay", new()
        {
            ["PaymentId"] = MemberId, ["Amount"] = "10", ["PaidOn"] = "2026-07-02", ["Method"] = "BankTransfer"
        });
        Assert.Contains(conflictAlert, conflictHtml);
        Assert.Single(Regex.Matches(conflictHtml, "role=\"alert\""));

        async Task<string> PostOrderAsync(string handler, Dictionary<string, string> fields)
        {
            fields["__RequestVerificationToken"] = token;
            using HttpResponseMessage response = await SendFormAsync(client, cookies, $"/orders/{OrderId}?handler={handler}", fields);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }

        static void AssertDisclosureOpen(string html, string summaryText, bool expectedOpen)
        {
            string pattern = $@"<details class=""prompt"" open=""open"">\s*<summary[^>]*>{Regex.Escape(summaryText)}(?:<span class=""sr-only"">[^<]+</span>)?</summary>";
            Assert.Equal(expectedOpen, Regex.IsMatch(html, pattern, RegexOptions.Singleline));
        }
    }

    [Fact]
    public async Task Should_AnnounceValidationAlert_When_CreditTermsOrBuyerFormsFailValidation()
    {
        const string defaultAlert = "<div class=\"alert alert-error\" role=\"alert\">Correct the fields below and try again.</div>";
        const string termsFailureAlert = "<div class=\"alert alert-error\" role=\"alert\">Unable to save your payment terms. Please try again.</div>";
        const string buyerFailureAlert = "<div class=\"alert alert-error\" role=\"alert\">Unable to save this buyer. Please try again.</div>";
        string buyer = $"/api/v1/credit/buyers/{ProductId}";

        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, CompleteWholesalerJson),
                ["/api/v1/credit"] = (HttpStatusCode.OK, $$"""
                    {"businessTerm":"Net30","privateTerm":"DueOnReceipt","paymentInstructions":"IBAN IE29","buyers":[{{BuyerJson}}],"hasMore":false}
                    """),
                [buyer] = (HttpStatusCode.OK, BuyerJson)
            }
        };
        await using var factory = CreateFactory(api);
        using var client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        string indexHtml = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/buyers"));
        Assert.DoesNotContain("role=\"alert\"", indexHtml);
        string token = ExtractToken(indexHtml);

        string rangeHtml = await PostAsync("/buyers", new()
        {
            ["BusinessTerm"] = "Net14", ["PrivateTerm"] = "Net7", ["CreditLimit"] = "-1"
        });
        Assert.Contains(defaultAlert, rangeHtml);
        Assert.Single(Regex.Matches(rangeHtml, "role=\"alert\""));
        Assert.Contains("Enter an amount in euro of 0 or more.", rangeHtml);

        api.Respond = request => request.Method == HttpMethod.Put && request.RequestUri?.AbsolutePath == "/api/v1/credit"
            ? (HttpStatusCode.BadRequest, """{"errors":{"PaymentInstructions":["Use at most 500 characters."]}}""")
            : null;
        string instructionsHtml = await PostAsync("/buyers", new()
        {
            ["BusinessTerm"] = "Net14", ["PrivateTerm"] = "Net7", ["CreditLimit"] = "", ["PaymentInstructions"] = new string('a', 501)
        });
        Assert.Contains(defaultAlert, instructionsHtml);
        Assert.Single(Regex.Matches(instructionsHtml, "role=\"alert\""));
        Assert.Contains("Use at most 500 characters.", instructionsHtml);

        api.Respond = request => request.Method == HttpMethod.Put && request.RequestUri?.AbsolutePath == "/api/v1/credit"
            ? (HttpStatusCode.ServiceUnavailable, "")
            : null;
        string termsUnavailableHtml = await PostAsync("/buyers", new()
        {
            ["BusinessTerm"] = "Net14", ["PrivateTerm"] = "Net7", ["CreditLimit"] = ""
        });
        Assert.Contains(termsFailureAlert, termsUnavailableHtml);
        Assert.Single(Regex.Matches(termsUnavailableHtml, "role=\"alert\""));

        api.Respond = null;
        string buyerHtml = WebUtility.HtmlDecode(await SendWithCookiesAsync(client, cookies, HttpMethod.Get, $"/buyers/{ProductId}"));
        Assert.DoesNotContain("role=\"alert\"", buyerHtml);

        api.Respond = request => request.Method == HttpMethod.Put && request.RequestUri?.AbsolutePath == buyer
            ? (HttpStatusCode.BadRequest, """{"errors":{"CreditLimit":["Enter the credit limit for this buyer."]}}""")
            : null;
        string missingLimitHtml = await PostAsync($"/buyers/{ProductId}", new()
        {
            ["Term"] = "", ["LimitChoice"] = "Own", ["CreditLimit"] = "", ["Status"] = "OnHold"
        });
        Assert.Contains(defaultAlert, missingLimitHtml);
        Assert.Single(Regex.Matches(missingLimitHtml, "role=\"alert\""));
        Assert.Contains("Enter the credit limit for this buyer.", missingLimitHtml);

        api.Respond = null;
        string buyerRangeHtml = await PostAsync($"/buyers/{ProductId}", new()
        {
            ["Term"] = "", ["LimitChoice"] = "Own", ["CreditLimit"] = "-1", ["Status"] = "OnHold"
        });
        Assert.Contains(defaultAlert, buyerRangeHtml);
        Assert.Single(Regex.Matches(buyerRangeHtml, "role=\"alert\""));

        api.Respond = request => request.Method == HttpMethod.Put && request.RequestUri?.AbsolutePath == buyer
            ? (HttpStatusCode.ServiceUnavailable, "")
            : null;
        string buyerUnavailableHtml = await PostAsync($"/buyers/{ProductId}", new()
        {
            ["Term"] = "", ["LimitChoice"] = "Standard", ["CreditLimit"] = "", ["Status"] = "Active"
        });
        Assert.Contains(buyerFailureAlert, buyerUnavailableHtml);
        Assert.Single(Regex.Matches(buyerUnavailableHtml, "role=\"alert\""));

        async Task<string> PostAsync(string url, Dictionary<string, string> fields)
        {
            fields["__RequestVerificationToken"] = token;
            using HttpResponseMessage response = await SendFormAsync(client, cookies, url, fields);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }

    private static void AssertFieldError(string html, string field, string errorId, int count = 1)
    {
        var controls = Regex.Matches(html, $"<(?:input|select|textarea) [^>]*name=\"{Regex.Escape(field)}\"[^>]*>")
            .Where(m => m.Value.Contains("aria-invalid=\"true\"")).ToArray();
        Assert.Equal(count, controls.Length);
        Assert.All(controls, control => Assert.Contains(errorId,
            Regex.Match(control.Value, "aria-describedby=\"([^\"]+)\"").Groups[1].Value.Split(' ')));
        Assert.Single(Regex.Matches(html, $" id=\"{Regex.Escape(errorId)}\""));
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
        public Func<HttpRequestMessage, (HttpStatusCode Status, string Json)?>? Respond { get; set; }

        public Dictionary<string, (HttpStatusCode Status, string Json)> Responses { get; } = new()
        {
            ["/api/v1/members/me"] = (HttpStatusCode.OK, ProfileJson),
            ["/api/v1/members/me/suspension"] = (HttpStatusCode.OK, """{"current":null}"""),
            ["/api/v1/alerts/unseen"] = (HttpStatusCode.OK, """{"count":0,"recent":[]}"""),
            ["/api/v1/places"] = (HttpStatusCode.OK, """["Cork","Cobh, Co. Cork"]"""),
            ["/api/v1/commerce/me/business/changes"] = (HttpStatusCode.OK, "[]")
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ActiveRoleHeaders.Add(request.Headers.TryGetValues(RoleSessionCookie.ActiveRoleHeader, out var values)
                ? string.Join(",", values)
                : null);

            (HttpStatusCode status, string json) = Respond?.Invoke(request)
                ?? (Responses.TryGetValue(request.RequestUri!.AbsolutePath, out var found)
                    ? found
                    : (HttpStatusCode.NotFound, "{}"));
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
