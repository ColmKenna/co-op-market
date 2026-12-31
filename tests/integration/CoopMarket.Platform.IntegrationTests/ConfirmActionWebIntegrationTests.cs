using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

public sealed class ConfirmActionWebIntegrationTests
{
    private const string Alice = "alice|api||Ally";
    private const string MemberId = "0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77";
    private const string ProfileJson =
        """{"id":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","displayName":"Ally","joinedAtUtc":"2026-12-23T10:00:00+00:00","isYou":true}""";
    private const string EmptyCommerceJson =
        """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}""";
    private const string MultiRoleJson =
        """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Wholesaler","Customer"],"defaultRole":"Wholesaler","needsBusinessProfile":true,"business":{"id":"11111111-1111-1111-1111-111111111111","name":"Emerald Growers","contactEmail":"trade@emerald.ie","isNotVatRegistered":false,"vatNumber":"IE1234567T","addressLine1":"12 Harbour View","addressLine2":null,"place":"Cobh, Co. Cork","postcode":"P24 AB12","isComplete":true,"missingFields":[],"createdAtUtc":"2026-12-26T12:00:00+00:00","updatedAtUtc":"2026-12-26T12:05:00+00:00"}}""";

    [Fact]
    public async Task Should_WrapExtendLoanAndReturnInConfirmActionPrompts_On_RequestsExchange()
    {
        Guid requestId = Guid.NewGuid();
        Guid listingId = Guid.NewGuid();
        DateOnly dueOn = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(3));
        DateOnly askedDueOn = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(10));
        string askedDay = askedDueOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        using var api = new StubApi
        {
            Responses =
            {
                [$"/api/v1/requests/{requestId}"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new RequestDto(
                    requestId, listingId, ListingKind.Item, "Ladder", "Painting", "This weekend",
                    RequestStatus.Accepted, DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(5),
                    IsYours: false, CanExtend: false, Guid.NewGuid(), "Bobby", DistanceKm: 2))),
                [$"/api/v1/exchanges/{requestId}"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new ExchangeDto(
                    ExchangeStatus.OnLoan, null, DateTimeOffset.UtcNow.AddDays(-1), null, null, null, null, [],
                    DueOn: dueOn, AskedDueOn: askedDueOn)))
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = WebUtility.HtmlDecode(await client.GetStringAsync($"/requests/{requestId}"));

        AssertPromptCount(html, 3);
        Assert.Contains("Due dates cannot be shortened once extended.", html);
        Assert.Contains("name=\"ConfirmExtension\" value=\"true\"", html);
        Assert.Contains($"handler=ExtendLoan", html);
        Assert.Contains($"name=\"dueOn\" value=\"{askedDay}\"", html);
        Assert.Contains("This permanently closes the loan and offers the listing to others again.", html);
        Assert.Contains("handler=Return", html);
        Assert.Contains("Confirm it's back", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
    }

    [Fact]
    public async Task Should_WrapApproveInConfirmActionPrompt_On_VerificationsDetails()
    {
        Guid verificationId = Guid.NewGuid();
        Guid pictureId = Guid.NewGuid();
        using var api = new StubApi
        {
            Responses =
            {
                [$"/api/v1/verifications/{verificationId}"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new VerificationDto(
                    verificationId, Guid.NewGuid(), "Bobby", "Robert Example", VerificationKind.Identity,
                    "Cork", HasMoved: false, IsNewAddress: false, DateTimeOffset.UtcNow.AddHours(-2),
                    VerificationStatus.Pending, null, null, [pictureId])))
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = WebUtility.HtmlDecode(await client.GetStringAsync($"/verifications/{verificationId}"));

        AssertPromptCount(html, 1);
        Assert.Contains("<summary class=\"btn btn-primary\">Approve</summary>", html);
        Assert.Contains("Approving permanently deletes the verification photos and full name, and notifies the member.", html);
        Assert.Contains($"action=\"/verifications/{verificationId}?handler=Approve\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Confirm approval", html);
        Assert.Contains("Select \u201cApprove\u201d again to cancel.", html);
    }

    [Fact]
    public async Task Should_WrapWithdrawInConfirmActionPrompt_On_OwnVerification()
    {
        Guid submissionId = Guid.NewGuid();
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/members/me/verifications"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new OwnVerificationDto(
                    null, "Cork", new OwnSubmissionDto(
                        submissionId, VerificationKind.Identity, VerificationStatus.Pending,
                        DateTimeOffset.UtcNow.AddHours(-1), null, HasMoved: false))))
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = WebUtility.HtmlDecode(await client.GetStringAsync("/Members/Verify"));

        AssertPromptCount(html, 1);
        Assert.Contains("<summary class=\"btn btn-secondary\">Withdraw and delete it</summary>", html);
        Assert.Contains("This permanently deletes your pending verification evidence.", html);
        Assert.Contains("action=\"/Members/Verify?handler=Withdraw\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"name=\"id\" value=\"{submissionId}\"", html);
        Assert.Contains("Confirm withdrawal and deletion", html);
    }

    [Fact]
    public async Task Should_WrapConversationCloseAndDeclineInPrompts_On_ModerationCase()
    {
        Guid openCaseId = Guid.NewGuid();
        Guid escalatedCaseId = Guid.NewGuid();
        Guid memberId = Guid.NewGuid();

        CaseReportDto report = new("Reporter", ReportReason.Unsafe, "Details", DateTimeOffset.UtcNow.AddHours(-3));

        using var api = new StubApi
        {
            Responses =
            {
                [$"/api/v1/moderation/cases/{openCaseId}"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new CaseDto(
                    new CaseSummaryDto(openCaseId, ReportSubject.Conversation, Guid.NewGuid(), "", memberId, "Bobby",
                        Severity.High, DateTimeOffset.UtcNow.AddHours(-3), null, null, [report, report]),
                    null, null, 0, []))),
                [$"/api/v1/moderation/cases/{escalatedCaseId}"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new CaseDto(
                    new CaseSummaryDto(escalatedCaseId, ReportSubject.Member, memberId, "", memberId, "Bobby",
                        Severity.Urgent, DateTimeOffset.UtcNow.AddHours(-3), CaseOutcome.Escalated, DateTimeOffset.UtcNow.AddHours(-1), [report]),
                    null, "Needs review", 0, []))),
                ["/api/v1/me"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new AccountDto(["SysAdmin"])))
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string openHtml = WebUtility.HtmlDecode(await client.GetStringAsync($"/moderation/{openCaseId}"));
        AssertPromptCount(openHtml, 2);
        Assert.Contains("Opening private messages is recorded permanently in case history.", openHtml);
        Assert.Contains($"action=\"/moderation/{openCaseId}?handler=Conversation\"", openHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Confirm and read conversation", openHtml);
        Assert.Contains("This permanently closes the case for every report above and notifies each reporter whether we acted.", openHtml);
        Assert.Contains("name=\"reportCount\" value=\"2\"", openHtml);
        Assert.Contains("Confirm and close the case", openHtml);

        string escalatedHtml = WebUtility.HtmlDecode(await client.GetStringAsync($"/moderation/{escalatedCaseId}"));
        AssertPromptCount(escalatedHtml, 1);
        Assert.Contains("<summary class=\"btn btn-secondary\">Close without suspending</summary>", escalatedHtml);
        Assert.Contains("This permanently closes this administrator escalation without suspending the member.", escalatedHtml);
        Assert.Contains("Confirm closure without suspending", escalatedHtml);
    }

    [Fact]
    public async Task Should_WrapConversationAndDecideInPrompts_On_ModerationClaim()
    {
        Guid claimId = Guid.NewGuid();
        using var api = new StubApi
        {
            Responses =
            {
                [$"/api/v1/moderation/claims/{claimId}"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new ClaimCaseDto(
                    new ClaimCaseSummaryDto(claimId, "Ladder", "Ally", "Bobby", ClaimKind.Damaged, ClaimStatus.Disputed,
                        DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1), null, null),
                    Guid.NewGuid(), Guid.NewGuid(), "Repair", DateTimeOffset.UtcNow.AddDays(-2), Steps: 4,
                    null, null,
                    new ClaimLoanDto(ExchangeStatus.Completed, "Nothing", DateOnly.FromDateTime(DateTime.UtcNow.Date),
                        DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-9),
                        DateOnly.FromDateTime(DateTime.UtcNow.Date), DateTimeOffset.UtcNow.AddDays(-6)),
                    [new ClaimCaseStatementDto(ClaimParty.Owner, "Broken rung", DateTimeOffset.UtcNow.AddDays(-5), false, [])],
                    [], [])))
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        string html = WebUtility.HtmlDecode(await client.GetStringAsync($"/moderation/claims/{claimId}"));

        AssertPromptCount(html, 2);
        Assert.Contains("Opening private messages is recorded permanently in moderator history.", html);
        Assert.Contains($"action=\"/moderation/claims/{claimId}?handler=Conversation\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Confirm and read conversation", html);
        Assert.Contains("name=\"steps\" value=\"4\"", html);
        Assert.Contains("two-year dispute mark", html);
        Assert.Contains("Confirm and close the claim", html);
    }

    [Fact]
    public async Task Should_WrapAffiliationActionsInConfirmActionPrompts_On_WholesalersAndAffiliations()
    {
        Guid pendingId = Guid.NewGuid();
        Guid activeId = Guid.NewGuid();

        using var spApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK,
                    """{"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","roles":["Salesperson"],"defaultRole":"Salesperson","needsBusinessProfile":false,"business":null}"""),
                ["/api/v1/commerce/wholesalers"] = (HttpStatusCode.OK, """{"wholesalers":[],"hasMore":false}"""),
                ["/api/v1/commerce/me/wholesalers"] = (HttpStatusCode.OK, $$"""
                    {
                        "pending":[{"id":"{{pendingId}}","businessId":"33333333-3333-3333-3333-333333333333","businessName":"Atlantic Catch","place":"Killybegs, Co. Donegal","status":"Pending","note":null,"requestedAtUtc":"2026-12-26T12:00:00+00:00","decidedAtUtc":null}],
                        "active":[{"id":"{{activeId}}","businessId":"44444444-4444-4444-4444-444444444444","businessName":"Emerald Growers","place":"Cobh, Co. Cork","status":"Accepted","note":null,"requestedAtUtc":"2026-12-25T12:00:00+00:00","decidedAtUtc":"2026-12-26T10:00:00+00:00"}]
                    }
                    """)
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> spFactory = CreateFactory(spApi);
        using HttpClient spClient = CreateClient(spFactory, Alice);

        string wholesalersHtml = WebUtility.HtmlDecode(await spClient.GetStringAsync("/commerce/wholesalers?query=Emerald&pageNumber=2"));
        AssertPromptCount(wholesalersHtml, 2);
        Assert.Contains($"name=\"affiliationId\" value=\"{pendingId}\"", wholesalersHtml);
        Assert.Contains($"name=\"affiliationId\" value=\"{activeId}\"", wholesalersHtml);
        Assert.Contains("name=\"query\" value=\"Emerald\"", wholesalersHtml);
        Assert.Contains("name=\"pageNumber\" value=\"2\"", wholesalersHtml);
        Assert.Contains("This permanently withdraws your pending request and notifies the wholesaler.", wholesalersHtml);
        Assert.Contains("This permanently ends your affiliation and notifies the wholesaler.", wholesalersHtml);

        using var wApi = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, MultiRoleJson),
                ["/api/v1/commerce/me/affiliations"] = (HttpStatusCode.OK, $$"""
                    {
                        "businessId":"11111111-1111-1111-1111-111111111111","businessName":"Emerald Growers","isBusinessComplete":true,
                        "pending":[{"id":"{{pendingId}}","salespersonMemberId":"55555555-5555-5555-5555-555555555555","salespersonName":"Sam Rep","status":"Pending","note":null,"requestedAtUtc":"2026-12-26T12:00:00+00:00","decidedAtUtc":null}],
                        "active":[{"id":"{{activeId}}","salespersonMemberId":"77777777-7777-7777-7777-777777777777","salespersonName":"Pat Rep","status":"Accepted","note":null,"requestedAtUtc":"2026-12-25T12:00:00+00:00","decidedAtUtc":"2026-12-26T10:00:00+00:00"}]
                    }
                    """)
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> wFactory = CreateFactory(wApi);
        using HttpClient wClient = CreateClient(wFactory, Alice);

        string affiliationsHtml = WebUtility.HtmlDecode(await wClient.GetStringAsync("/commerce/affiliations"));
        AssertPromptCount(affiliationsHtml, 2);
        Assert.Contains($"name=\"affiliationId\" value=\"{pendingId}\"", affiliationsHtml);
        Assert.Contains($"name=\"affiliationId\" value=\"{activeId}\"", affiliationsHtml);
        Assert.Contains("This permanently declines the request and notifies the salesperson.", affiliationsHtml);
        Assert.Contains("This permanently ends the affiliation and notifies the salesperson.", affiliationsHtml);
    }

    [Fact]
    public async Task Should_RequireConfirmationCheckboxWhenAddingNewRoles_AndPreserveSelections()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, EmptyCommerceJson),
                ["/api/v1/commerce/me/roles"] = (HttpStatusCode.OK, MultiRoleJson)
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        string getHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/commerce/roles");
        AssertPromptCount(getHtml, 1);
        Assert.Contains("name=\"ConfirmPermanentRoles\"", getHtml);

        // 1. Submitting a new role without checking ConfirmPermanentRoles fails validation without calling the API.
        using HttpResponseMessage invalidPost = await SendFormAsync(
            client, cookies, "/commerce/roles",
            [
                new("SelectedRoles", "Wholesaler"),
                new("SelectedRoles", "Customer"),
                new("DefaultRole", "Wholesaler"),
                new("__RequestVerificationToken", ExtractToken(getHtml))
            ]);

        Assert.Equal(HttpStatusCode.OK, invalidPost.StatusCode);
        Assert.DoesNotContain("/api/v1/commerce/me/roles", api.RequestedPaths);

        string invalidHtml = WebUtility.HtmlDecode(await invalidPost.Content.ReadAsStringAsync());
        Assert.Contains("class=\"alert alert-error\" role=\"alert\"", invalidHtml);
        Assert.Contains("Confirm that you understand added marketplace roles cannot be removed.", invalidHtml);
        Assert.Contains("<details class=\"prompt\" open=\"open\">", invalidHtml);
        Assert.Contains("aria-invalid=\"true\"", invalidHtml);
        Assert.Contains("value=\"Wholesaler\" checked=\"checked\"", invalidHtml);
        Assert.Contains("value=\"Customer\" checked=\"checked\"", invalidHtml);

        // 2. Submitting again with ConfirmPermanentRoles checked succeeds and saves via the API.
        using HttpResponseMessage validPost = await SendFormAsync(
            client, cookies, "/commerce/roles",
            [
                new("SelectedRoles", "Wholesaler"),
                new("SelectedRoles", "Customer"),
                new("DefaultRole", "Wholesaler"),
                new("ConfirmPermanentRoles", "true"),
                new("__RequestVerificationToken", ExtractToken(invalidHtml))
            ]);

        Assert.Equal(HttpStatusCode.Redirect, validPost.StatusCode);
        Assert.Contains("/api/v1/commerce/me/roles", api.RequestedPaths);
    }

    [Fact]
    public async Task Should_AllowChangingDefaultRoleWithoutConfirmationCheckbox_When_NoNewRolesAdded()
    {
        using var api = new StubApi
        {
            Responses =
            {
                ["/api/v1/commerce/me"] = (HttpStatusCode.OK, MultiRoleJson),
                ["/api/v1/commerce/me/roles"] = (HttpStatusCode.OK, MultiRoleJson)
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);
        var cookies = new CookieContainer();

        string getHtml = await SendWithCookiesAsync(client, cookies, HttpMethod.Get, "/commerce/roles");

        using HttpResponseMessage response = await SendFormAsync(
            client, cookies, "/commerce/roles",
            [
                new("SelectedRoles", "Wholesaler"),
                new("SelectedRoles", "Customer"),
                new("DefaultRole", "Customer"),
                new("__RequestVerificationToken", ExtractToken(getHtml))
            ]);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/api/v1/commerce/me/roles", api.RequestedPaths);
    }

    private static void AssertPromptCount(string html, int expectedCount)
    {
        int actual = Regex.Matches(html, "<details class=\"prompt\"(\\s+open=\"open\")?>").Count;
        Assert.Equal(expectedCount, actual);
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
        HttpClient client, CookieContainer cookies, string path, IEnumerable<KeyValuePair<string, string>> fields) =>
        SendRawAsync(client, cookies, HttpMethod.Post, path, new FormUrlEncodedContent(fields));

    private static string ExtractToken(string html)
    {
        Match match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    private sealed class StubApi : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];

        public Dictionary<string, (HttpStatusCode Status, string Json)> Responses { get; } = new()
        {
            ["/api/v1/members/me"] = (HttpStatusCode.OK, ProfileJson),
            ["/api/v1/members/me/suspension"] = (HttpStatusCode.OK, """{"current":null}"""),
            ["/api/v1/alerts/unseen"] = (HttpStatusCode.OK, """{"count":0,"recent":[]}"""),
            ["/api/v1/places"] = (HttpStatusCode.OK, """["Cork","Cobh, Co. Cork"]"""),
            ["/api/v1/commerce/me"] = (HttpStatusCode.OK, EmptyCommerceJson),
            ["/api/v1/members/me/area-prompt"] = (HttpStatusCode.OK, """{"show":false}""")
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            RequestedPaths.Add(path);

            (HttpStatusCode status, string json) = Responses.TryGetValue(path, out var found)
                ? found
                : (HttpStatusCode.NotFound, "{}");
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
