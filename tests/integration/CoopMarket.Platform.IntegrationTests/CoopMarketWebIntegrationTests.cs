using System.Net;
using System.Text.RegularExpressions;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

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

        Assert.Equal(
            ["GET /api/v1/alerts/unseen", "GET /api/v1/commerce/me", $"GET {SuspensionAddress}", "PUT /api/v1/members/me {\"displayName\":\"Ally\"}"],
            api.Requests.Order(StringComparer.Ordinal));
        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.Contains($"href=\"{ProfilePath}\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Sign out", html);
        Assert.DoesNotContain("role=\"alert\"", html);
        Assert.Matches("<summary class=\"btn btn-secondary notifications-trigger\">\\s*Notifications\\s*</summary>", html); // no count, because there is nothing new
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

        Assert.Contains("<title>Home - coop-market</title>", html);
        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("Sign out", html);
    }

    [Fact]
    public async Task Should_ShowThePublicDetails_When_AnotherMemberOpensAProfile()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile);
        (HttpStatusCode status, string html) = await GetAsync(api, ProfilePath, "bob|api||Bob");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Ally - coop-market</title>", html);
        Assert.Contains("<h1>Ally</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains("Joined 23 December 2026", html);
        Assert.Contains("Not yet verified", html);
        Assert.DoesNotContain("alice", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "Member not found", "Member not found")]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, "Member profile unavailable", "role=\"alert\"")]
    [InlineData(null, HttpStatusCode.ServiceUnavailable, "Member profile unavailable", "role=\"alert\"")]
    public async Task Should_Explain_When_ProfileCannotBeShown(
        HttpStatusCode? answer, HttpStatusCode expected, string expectedHeading, string message)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, ProfilePath, Alice);

        Assert.Equal(expected, status);
        Assert.Contains($"<title>{expectedHeading} - coop-market</title>", html);
        Assert.Contains($"<h1>{expectedHeading}</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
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
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Should_ExplainWithHeadingAndTitle_When_BorrowedCannotBeShown(HttpStatusCode? answer)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, "/Borrowed", Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Borrowed items unavailable - coop-market</title>", html);
        Assert.Contains("<h1>Borrowed items unavailable</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("href=\"/\">Return to the home page</a>", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "Listing not found", "It may have been deleted.")]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, "Listing unavailable", "role=\"alert\"")]
    [InlineData(null, HttpStatusCode.ServiceUnavailable, "Listing unavailable", "role=\"alert\"")]
    public async Task Should_ExplainWithHeadingAndTitle_When_ListingCannotBeShown(
        HttpStatusCode? answer, HttpStatusCode expected, string expectedHeading, string message)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, ListingPath, Alice);

        Assert.Equal(expected, status);
        Assert.Contains($"<title>{expectedHeading} - coop-market</title>", html);
        Assert.Contains($"<h1>{expectedHeading}</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains(message, html);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Should_ExplainWithHeadingAndTitle_When_ListingEditCannotBeLoaded(HttpStatusCode? answer)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, ListingPath + "/edit", Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Listing unavailable - coop-market</title>", html);
        Assert.Contains("<h1>Listing unavailable</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("href=\"/\">Return to the home page</a>", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "Request not found", "Check the link")]
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, "Request unavailable", "role=\"alert\"")]
    [InlineData(null, HttpStatusCode.ServiceUnavailable, "Request unavailable", "role=\"alert\"")]
    public async Task Should_ExplainWithHeadingAndTitle_When_RequestCannotBeShown(
        HttpStatusCode? answer, HttpStatusCode expected, string expectedHeading, string message)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Equal(expected, status);
        Assert.Contains($"<title>{expectedHeading} - coop-market</title>", html);
        Assert.Contains($"<h1>{expectedHeading}</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains(message, html);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Should_ExplainWithHeadingAndTitle_When_NewRequestCannotBeShown(HttpStatusCode? answer)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, "/requests/new?listing=11111111-1111-1111-1111-111111111111", Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Request unavailable - coop-market</title>", html);
        Assert.Contains("<h1>Request unavailable</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("href=\"/listings\">Browse listings</a>", html);
    }

    [Theory]
    [InlineData("available-item", "Ask to borrow: Ladder")]
    [InlineData("available-produce", "Ask for some: Apples")]
    [InlineData("unavailable", "No longer available")]
    [InlineData("not-found", "No longer available")]
    [InlineData("overdue", "Return overdue items first")]
    public async Task Should_SetStateSpecificHeadingAndTitle_When_OpeningNewRequest(string scenario, string expectedHeading)
    {
        string listingJson = scenario switch
        {
            "available-produce" => Listing.Replace("\"isYours\":true", "\"isYours\":false")
                .Replace("\"kind\":\"Item\"", "\"kind\":\"Produce\"")
                .Replace("\"title\":\"Ladder\"", "\"title\":\"Apples\""),
            "unavailable" => Listing.Replace("\"isYours\":true", "\"isYours\":false")
                .Replace("\"isAvailable\":true", "\"isAvailable\":false"),
            _ => Listing.Replace("\"isYours\":true", "\"isYours\":false")
        };
        using var api = new StubApi(HttpStatusCode.OK, listingJson)
        {
            Others =
            {
                ["/api/v1/loans"] = scenario == "overdue" ? Loans : "[]"
            },
            Statuses = scenario == "not-found"
                ? new() { ["/api/v1/listings/11111111-1111-1111-1111-111111111111"] = HttpStatusCode.NotFound }
                : []
        };
        (HttpStatusCode status, string html) = await GetAsync(api, "/requests/new?listing=11111111-1111-1111-1111-111111111111", Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"<title>{expectedHeading} - coop-market</title>", html);
        Assert.Contains($"<h1>{expectedHeading}</h1>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
        Assert.DoesNotContain("role=\"alert\"", html);
    }

    [Fact]
    public async Task Should_KeepPrimaryHeadingAndShowInlineAlert_When_SecondaryApiFails()
    {
        // 1. Listings/Details: listing loads, secondary requests call fails
        using (var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false"))
        {
            Statuses = { ["/api/v1/requests"] = HttpStatusCode.ServiceUnavailable }
        })
        {
            (HttpStatusCode status, string html) = await GetAsync(api, ListingPath, Alice);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Ladder - coop-market</title>", html);
            Assert.Contains("<h1>Ladder</h1>", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
            Assert.Contains("role=\"alert\"", html);
        }

        // 2. Listings/Edit: listing loads, secondary places call fails
        using (var api = new StubApi(HttpStatusCode.OK, Listing)
        {
            Statuses = { ["/api/v1/places"] = HttpStatusCode.ServiceUnavailable }
        })
        {
            (HttpStatusCode status, string html) = await GetAsync(api, ListingPath + "/edit", Alice);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Edit your listing - coop-market</title>", html);
            Assert.Contains("<h1>Edit your listing</h1>", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
            Assert.Contains("role=\"alert\"", html);
        }

        // 3. Requests/Details: accepted request loads, secondary exchange call fails
        using (var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Statuses = { [ExchangeAddress] = HttpStatusCode.ServiceUnavailable }
        })
        {
            (HttpStatusCode status, string html) = await GetAsync(api, RequestPath, Alice);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Request: Ladder - coop-market</title>", html);
            Assert.Contains("<h1>Request from Ally: Ladder</h1>", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
            Assert.Contains("role=\"alert\"", html);
        }

        // 4. Requests/New: listing loads, secondary loans call fails
        using (var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false"))
        {
            Statuses = { ["/api/v1/loans"] = HttpStatusCode.ServiceUnavailable }
        })
        {
            (HttpStatusCode status, string html) = await GetAsync(api, "/requests/new?listing=11111111-1111-1111-1111-111111111111", Alice);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Ask to borrow: Ladder - coop-market</title>", html);
            Assert.Contains("<h1>Ask to borrow: Ladder</h1>", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<h1\\b"));
            Assert.Contains("role=\"alert\"", html);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Should_ExplainWithHeadingTitleAndRecoveryLink_When_SuspensionPageFails(HttpStatusCode? answer)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, "/Suspension", Alice);
        string main = ExtractMain(html);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Account status unavailable - coop-market</title>", html);
        Assert.Contains("<h1>Account status unavailable</h1>", main);
        Assert.Single(Regex.Matches(main, "<h1\\b"));
        Assert.Single(Regex.Matches(main, "role=\"alert\""));
        Assert.Single(Regex.Matches(main, "href=\"/Activity\""));
        Assert.Contains("href=\"/Activity\">See your activity</a>", main);
    }

    [Theory]
    [InlineData(true, "Your account is suspended")]
    [InlineData(false, "Your account")]
    public async Task Should_SetStateSpecificHeadingAndTitle_When_OpeningSuspensionPage(bool isSuspended, string expectedHeading)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                [SuspensionAddress] = isSuspended ? Suspended : """{"current":null}"""
            }
        };
        (HttpStatusCode status, string html) = await GetAsync(api, "/Suspension", Alice);
        string main = ExtractMain(html);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"<title>{expectedHeading} - coop-market</title>", html);
        Assert.Contains($"<h1>{expectedHeading}</h1>", main);
        Assert.Single(Regex.Matches(main, "<h1\\b"));
        if (!isSuspended)
            Assert.DoesNotContain("role=\"alert\"", main);
    }

    public static TheoryData<string, HttpStatusCode?, HttpStatusCode, string, string, string> SevenDetailAndClaimErrorCases()
    {
        var data = new TheoryData<string, HttpStatusCode?, HttpStatusCode, string, string, string>();
        (string Path, string UnavailableHeading, string NotFoundHeading, string RecoveryHref, string RecoveryText)[] pages =
        [
            ("/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension", "Suspension unavailable", "Member not found", "/suspensions", "Members to review"),
            ($"/verifications/{VerificationId}", "Verification unavailable", "Verification not found", "/verifications", "Verification"),
            ("/claims/new/33333333-3333-3333-3333-333333333333", "Claim unavailable", "Loan not found", "/Activity", "See your activity"),
            (ClaimPath, "Claim unavailable", "Claim not found", "/Activity", "See your activity"),
            ($"/moderation/{CaseId}", "Report unavailable", "Report not found", "/moderation", "Reports to review"),
            ("/moderation" + ClaimPath, "Claim unavailable", "Claim not found", "/moderation/claims", "Claims to review")
        ];

        foreach (var page in pages)
        {
            data.Add(page.Path, HttpStatusCode.NotFound, HttpStatusCode.NotFound, page.NotFoundHeading, page.RecoveryHref, page.RecoveryText);
            data.Add(page.Path, HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, page.UnavailableHeading, page.RecoveryHref, page.RecoveryText);
            data.Add(page.Path, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, page.UnavailableHeading, page.RecoveryHref, page.RecoveryText);
            data.Add(page.Path, null, HttpStatusCode.ServiceUnavailable, page.UnavailableHeading, page.RecoveryHref, page.RecoveryText);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SevenDetailAndClaimErrorCases))]
    public async Task Should_ExplainWithHeadingTitleAndRecoveryLink_When_DetailOrClaimPageCannotBeShown(
        string path,
        HttpStatusCode? apiAnswer,
        HttpStatusCode expectedStatus,
        string expectedHeading,
        string recoveryHref,
        string recoveryText)
    {
        using var api = new StubApi(apiAnswer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, path, Alice);
        string main = ExtractMain(html);

        Assert.Equal(expectedStatus, status);
        Assert.Contains($"<title>{expectedHeading} - coop-market</title>", html);
        Assert.Contains($"<h1>{expectedHeading}</h1>", main);
        Assert.Single(Regex.Matches(main, "<h1\\b"));
        Assert.Single(Regex.Matches(main, $"href=\"{Regex.Escape(recoveryHref)}\""));

        if (expectedStatus == HttpStatusCode.ServiceUnavailable)
        {
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.Contains($"href=\"{recoveryHref}\">{recoveryText}</a>", main);
        }
        else
        {
            Assert.DoesNotContain("role=\"alert\"", main);
        }
    }

    [Fact]
    public async Task Should_SetListingTitleInPageTitle_When_OpeningNewClaim()
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others = { [ExchangeAddress] = WithHandover("OnLoan", "\"possibleClaims\":[\"Damaged\"]") }
        };
        (HttpStatusCode status, string html) = await GetAsync(api, "/claims/new/33333333-3333-3333-3333-333333333333", Alice);
        string main = ExtractMain(html);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Raise a claim: Ladder - coop-market</title>", html);
        Assert.Contains("<h1>Raise a claim: Ladder</h1>", main);
        Assert.Single(Regex.Matches(main, "<h1\\b"));
        Assert.DoesNotContain("role=\"alert\"", main);
    }

    [Fact]
    public async Task Should_KeepLoadedHeadingAndShowInlineAlert_When_PostFailsOnDetailOrClaimPage()
    {
        static HttpResponseMessage? FailMutations(HttpRequestMessage request) =>
            request.Method != HttpMethod.Get && request.RequestUri?.AbsolutePath != "/api/v1/members/me"
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : null;

        // 1. Claims/New
        using (var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others = { [ExchangeAddress] = WithHandover("OnLoan", "\"possibleClaims\":[\"Damaged\"]") },
            Respond = FailMutations
        })
        {
            const string path = "/claims/new/33333333-3333-3333-3333-333333333333";
            (HttpStatusCode status, string html) = await PostFormAsync(
                api, path, path,
                new Dictionary<string, string> { ["id"] = Guid.NewGuid().ToString(), ["kind"] = "Damaged", ["text"] = "Broken", ["wanted"] = "Fix it" },
                Alice, multipart: true);
            string main = ExtractMain(html);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Raise a claim: Ladder - coop-market</title>", html);
            Assert.Contains("<h1>Raise a claim: Ladder</h1>", main);
            Assert.Single(Regex.Matches(main, "<h1\\b"));
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.DoesNotContain("Claim unavailable", html);
        }

        // 2. Claims/Details
        using (var api = new StubApi(HttpStatusCode.OK, Claim.Replace("\"isYours\":false,\"memberName\"", "\"isYours\":true,\"memberName\""))
        {
            Respond = FailMutations
        })
        {
            (HttpStatusCode status, string html) = await PostFormAsync(
                api, ClaimPath, ClaimPath + "?handler=Withdraw", new Dictionary<string, string>(), Alice);
            string main = ExtractMain(html);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Claim: Ladder - coop-market</title>", html);
            Assert.Contains("<h1>Ladder</h1>", main);
            Assert.Single(Regex.Matches(main, "<h1\\b"));
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.DoesNotContain("Claim unavailable", html);
        }

        // 3. Suspensions/Member
        using (var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"memberName":"Ally","isYou":false,"suspensions":[{"id":"{{CaseId}}","reason":"Sold","privateNote":null,"caseId":null,"startedBy":"root","startedAtUtc":"2026-07-01T10:00:00+00:00","endedBy":"root","endedAtUtc":"2026-07-02T10:00:00+00:00"}]}""")
        {
            Respond = FailMutations
        })
        {
            const string path = "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension";
            (HttpStatusCode status, string html) = await PostFormAsync(
                api, path, path + "?handler=Suspend",
                new Dictionary<string, string> { ["suspension"] = Guid.NewGuid().ToString(), ["reason"] = "Rule broken" },
                Alice);
            string main = ExtractMain(html);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Suspension: Ally - coop-market</title>", html);
            Assert.Contains("<h1>Ally</h1>", main);
            Assert.Single(Regex.Matches(main, "<h1\\b"));
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.DoesNotContain("Suspension unavailable", html);
        }

        // 4. Verifications/Details
        using (var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"id":"{{VerificationId}}","memberId":"{{VerificationId}}","memberName":"Ally","fullName":"Alice","kind":"Address","place":"Cork, Co. Cork","hasMoved":false,"isNewAddress":true,"sentAtUtc":"2027-03-01T10:00:00+00:00","status":"Pending","decidedAtUtc":null,"reason":null,"pictureIds":["{{VerificationId}}"]}""")
        {
            Respond = FailMutations
        })
        {
            string path = $"/verifications/{VerificationId}";
            (HttpStatusCode status, string html) = await PostFormAsync(
                api, path, path + "?handler=Approve", new Dictionary<string, string>(), Alice);
            string main = ExtractMain(html);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Verify Ally - coop-market</title>", html);
            Assert.Contains("<h1>Verify Ally</h1>", main);
            Assert.Single(Regex.Matches(main, "<h1\\b"));
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.DoesNotContain("Verification unavailable", html);
        }

        // 5. Moderation/Case
        using (var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"case":{{Case}},"description":"Six metres","note":null,"earlierCases":0,"events":[]}""")
        {
            Respond = FailMutations
        })
        {
            string path = $"/moderation/{CaseId}";
            (HttpStatusCode status, string html) = await PostFormAsync(
                api, path, path + "?handler=Rank",
                new Dictionary<string, string> { ["severity"] = "Urgent" },
                Alice);
            string main = ExtractMain(html);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Listing by Ally: Ladder &lt;b&gt; - coop-market</title>", html);
            Assert.Contains("<h1>Listing by Ally: Ladder &lt;b&gt;</h1>", main);
            Assert.Single(Regex.Matches(main, "<h1\\b"));
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.DoesNotContain("Report unavailable", html);
        }

        // 6. Moderation/Claim
        using (var api = new StubApi(HttpStatusCode.OK, ClaimCase)
        {
            Respond = FailMutations
        })
        {
            string path = "/moderation" + ClaimPath;
            (HttpStatusCode status, string html) = await PostFormAsync(
                api, path, path + "?handler=Conversation", new Dictionary<string, string>(), "mod|api");
            string main = ExtractMain(html);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("<title>Claim: Ladder - coop-market</title>", html);
            Assert.Contains("<h1>Claim: Ladder</h1>", main);
            Assert.Single(Regex.Matches(main, "<h1\\b"));
            Assert.Single(Regex.Matches(main, "role=\"alert\""));
            Assert.DoesNotContain("Claim unavailable", html);
        }
    }

    private static string ExtractMain(string html)
    {
        Match match = Regex.Match(html, "<main\\b[^>]*>(.*?)</main>", RegexOptions.Singleline);
        Assert.True(match.Success, "Expected <main> element in rendered HTML.");
        return match.Groups[1].Value;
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
    public async Task Should_StreamListingPhotosWithPrivateCacheHeadersAndForwardRevalidation()
    {
        const string photoId = "22222222-2222-2222-2222-222222222222";
        const string expectedETag = "\"22222222222222222222222222222222\"";
        const string expectedCacheControl = "max-age=86400, private";
        byte[] jpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46];
        List<string?> forwardedIfNoneMatch = [];

        using var handler = new DelegateHandler(request =>
        {
            string? ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out IEnumerable<string>? values)
                ? string.Join(", ", values)
                : null;
            forwardedIfNoneMatch.Add(ifNoneMatch);

            if (ifNoneMatch == expectedETag)
            {
                var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
                notModified.Headers.TryAddWithoutValidation("Cache-Control", expectedCacheControl);
                notModified.Headers.TryAddWithoutValidation("ETag", expectedETag);
                return notModified;
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(jpegBytes)
            };
            ok.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            ok.Headers.TryAddWithoutValidation("Cache-Control", expectedCacheControl);
            ok.Headers.TryAddWithoutValidation("ETag", expectedETag);
            return ok;
        });

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateWebFactory(handler);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        string photoPath = $"{ListingPath}/photos/{photoId}";
        using HttpResponseMessage response = await client.GetAsync(photoPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedCacheControl, response.Headers.CacheControl?.ToString());
        Assert.Equal(expectedETag, response.Headers.ETag?.ToString());
        Assert.Equal(jpegBytes, await response.Content.ReadAsByteArrayAsync());

        using var revalidation = new HttpRequestMessage(HttpMethod.Get, photoPath);
        revalidation.Headers.TryAddWithoutValidation("If-None-Match", expectedETag);
        using HttpResponseMessage notModifiedResponse = await client.SendAsync(revalidation);
        Assert.Equal(HttpStatusCode.NotModified, notModifiedResponse.StatusCode);
        Assert.Equal(expectedCacheControl, notModifiedResponse.Headers.CacheControl?.ToString());
        Assert.Equal(expectedETag, notModifiedResponse.Headers.ETag?.ToString());
        Assert.Empty(await notModifiedResponse.Content.ReadAsByteArrayAsync());
        Assert.Equal([null, expectedETag], forwardedIfNoneMatch);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task Should_NotSetCacheHeaders_When_ListingPhotoRequestFails(HttpStatusCode? upstreamStatus)
    {
        using var api = new StubApi(upstreamStatus, "");
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateWebFactory(api);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync($"{ListingPath}/photos/22222222-2222-2222-2222-222222222222");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.CacheControl);
        Assert.Null(response.Headers.ETag);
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
    [InlineData("/listings?place=Cork&availableOnly=true", "radiusKm=25&page=1&availableOnly=true")]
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
    [InlineData("/Activity")]
    [InlineData("/Borrowed")]
    [InlineData("/requests/new?listing=11111111-1111-1111-1111-111111111111")]
    [InlineData(RequestPath)]
    public async Task Should_NeedSignIn(string path)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        (HttpStatusCode status, _) = await GetAsync(api, path, user: null);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Empty(api.Requests);
    }

    private const string RequestPath = "/requests/33333333-3333-3333-3333-333333333333";

    private const string Request =
        """{"id":"33333333-3333-3333-3333-333333333333","listingId":"11111111-1111-1111-1111-111111111111","listingKind":"Item","listingTitle":"Ladder","purpose":"Painting <b>","timing":"Saturday","status":"Open","createdAtUtc":"2026-07-01T23:30:00+00:00","expiresAtUtc":"2026-07-08T23:30:00+00:00","isYours":false,"canExtend":false,"memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","memberName":"Ally","distanceKm":14}""";

    [Theory]
    [InlineData("[]", true, true, null)]
    [InlineData("[]", false, false, null)]
    [InlineData("Open", true, false, "You have asked for this.")]
    [InlineData("Accepted", true, true, "Ally said yes to your request.")]
    public async Task Should_LetAMemberAskOnce_When_TheListingIsAvailable(string requests, bool isAvailable, bool canAsk, string? message)
    {
        using var api = new StubApi(
            HttpStatusCode.OK,
            Listing.Replace("\"isYours\":true", "\"isYours\":false,\"distanceKm\":14")
                .Replace("\"isAvailable\":true", $"\"isAvailable\":{(isAvailable ? "true" : "false")}"))
        {
            Others =
            {
                ["/api/v1/requests"] = requests == "[]"
                    ? "[]"
                    : $$"""[{"id":"33333333-3333-3333-3333-333333333333","listingId":"11111111-1111-1111-1111-111111111111","listingTitle":"Ladder","status":"{{requests}}","isYours":true,"memberName":"Ally"}]"""
            }
        };
        (_, string html) = await GetAsync(api, ListingPath, "bob|api||Bobby");

        Assert.Equal(canAsk, html.Contains("href=\"/requests/new?listing=11111111-1111-1111-1111-111111111111\">Ask to borrow</a>"));
        Assert.Equal(message is not null, html.Contains($"href=\"{RequestPath}\""));
        if (message is not null)
            Assert.Contains(message, html);
        Assert.Contains("Not yet verified. No reviews or vouches yet.", html);
        Assert.Contains("About 14 km from you.", html);
        Assert.DoesNotContain("role=\"alert\"", html);
        Assert.DoesNotContain(api.Requests, request => request.Contains("area-prompt"));
    }

    [Theory]
    [InlineData("""{"show":true}""", true)]
    [InlineData("""{"show":false}""", false)]
    public async Task Should_AskForALocation_When_TheApiSaysItIsTheFirstTime(string answer, bool expected)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"distanceKm\":14", "\"distanceKm\":null"))
        {
            Others = { ["/api/v1/members/me/area-prompt"] = answer }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Equal(expected, html.Contains(">Set your location</a> to see roughly how far away people are."));
        Assert.DoesNotContain("km from you", html);
    }

    [Theory]
    [InlineData(false, "Open", false, "Waiting for your answer.", "Say yes")]
    [InlineData(false, "Accepted", false, "You said yes.", null)]
    [InlineData(false, "Expired", false, "Closed without an answer.", null)]
    [InlineData(true, "Open", false, "Waiting for Ally to answer.", null)]
    [InlineData(true, "Open", true, "Waiting for Ally to answer.", "Keep it open for another week")]
    [InlineData(true, "Accepted", false, "Ally said yes.", null)]
    [InlineData(true, "Declined", false, "Ally said no this time.", null)]
    [InlineData(true, "ListingClosed", false, "Closed, because someone else collected it.", null)]
    [InlineData(true, "ListingRemoved", false, "Closed, because the listing was deleted.", null)]
    public async Task Should_ShowHowTheRequestStandsAndWhatCanBeDone(
        bool isYours, string status, bool canExtend, string message, string? button)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", $"\"status\":\"{status}\"")
            .Replace("\"isYours\":false", isYours ? "\"isYours\":true" : "\"isYours\":false")
            .Replace("\"canExtend\":false", canExtend ? "\"canExtend\":true" : "\"canExtend\":false"))
        {
            Others = { [ExchangeAddress] = Exchange }
        };
        (HttpStatusCode answer, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Equal(HttpStatusCode.OK, answer);
        Assert.Contains($"<strong>{message}</strong>", html);
        Assert.Contains("Painting &lt;b&gt;", html);
        Assert.Contains("2 July at 00:30", html); // Irish time
        Assert.Equal(status == "Open", html.Contains("It closes on 9 July at 00:30."));
        Assert.Contains("About 14 km from you.", html);
        Assert.Equal(button == "Say yes", html.Contains(">Say yes</button>"));
        Assert.DoesNotContain(">Say no</button>", html);
        Assert.Equal(button == "Say yes", html.Contains("<summary>Say no</summary>")
            && html.Contains("This closes the request for good and lets Ally know.")
            && html.Contains("name=\"accept\" value=\"false\"")
            && html.Contains(">Say no for good</button>"));
        Assert.Equal(button?.StartsWith("Keep") == true, html.Contains(">Keep it open for another week</button>"));
        Assert.Equal(status != "ListingRemoved", html.Contains(">See the listing</a>"));
    }

    private const string ExchangeAddress = "/api/v1/exchanges/33333333-3333-3333-3333-333333333333";

    private const string Exchange =
        """{"status":"Arranging","agreed":null,"agreedAtUtc":null,"proposed":null,"closedByYou":null,"closedAtUtc":null,"closeReason":null,"messages":[{"id":"55555555-5555-5555-5555-555555555555","isYours":false,"text":"At ten? <i>","inReturn":null,"returnBy":null,"sentAtUtc":"2026-07-01T23:30:00+00:00"}]}""";

    private const string Terms =
        """{"id":"66666666-6666-6666-6666-666666666666","isYours":false,"inReturn":"Eggs","returnBy":"2026-07-10"}""";

    [Theory]
    [InlineData("Arranging", false, false, "You said yes.", "Propose terms", "End it", false)]
    [InlineData("Arranging", false, true, "You said yes.", "Propose something else", "End it", true)]
    [InlineData("Agreed", true, false, "You and Ally agreed terms.", "Propose a change", "Cancel for good", false)]
    [InlineData("Agreed", true, true, "You and Ally agreed terms.", "Propose a change", "Cancel for good", true)]
    [InlineData("Abandoned", false, false, "Ally ended this.", null, null, false)]
    [InlineData("Cancelled", true, false, "Ally ended this.", null, null, false)]
    public async Task Should_OfferWhatCanBeDone_When_TheExchangeStandsLikeThis(
        string status, bool isAgreed, bool isProposed, string message, string? propose, string? end, bool canAccept)
    {
        bool isOpen = end is not null;
        string exchange = Exchange.Replace("Arranging", status);
        if (isAgreed)
            exchange = exchange.Replace("\"agreed\":null", "\"agreed\":" + Terms);
        if (isProposed)
            exchange = exchange.Replace("\"proposed\":null", "\"proposed\":" + Terms);
        if (!isOpen)
            exchange = exchange.Replace("\"closedByYou\":null", "\"closedByYou\":false").Replace("\"closeReason\":null", "\"closeReason\":\"It broke\"");
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others = { [ExchangeAddress] = exchange }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains($"<strong>{message}</strong>", html);
        Assert.Contains("At ten? &lt;i&gt;", html);
        Assert.Equal(isAgreed || isProposed, html.Contains("<dd>10 July 2026</dd>"));
        Assert.Equal(canAccept, html.Contains(">Accept these terms</button>"));
        Assert.Equal(isAgreed && isProposed, html.Contains("the agreed terms above still apply"));
        Assert.Equal(isOpen, html.Contains(">Send message</button>"));
        Assert.Equal(!isOpen, html.Contains("The reason given: <span class=\"multiline\">It broke</span>"));
        if (isOpen)
        {
            Assert.Contains($"<summary>{propose}</summary>", html);
            Assert.Contains($">{end}</button>", html);
        }
        else
        {
            Assert.DoesNotContain("<form method=\"post\" class=\"form-stack\"", html);
            Assert.DoesNotContain("Send proposal", html);
        }
    }

    [Theory]
    [InlineData("Item", true)]
    [InlineData("Produce", false)]
    public async Task Should_ShowReturnDateHintAndIrishBoundsOnlyForItemRequests(string listingKind, bool hasReturnBy)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero));
        string request = Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"")
            .Replace("\"listingKind\":\"Item\"", $"\"listingKind\":\"{listingKind}\"");
        using var api = new StubApi(HttpStatusCode.OK, request)
        {
            Others = { [ExchangeAddress] = Exchange }
        };
        (HttpStatusCode status, string html) = await GetAsync(api, RequestPath, Alice, clock: clock);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(hasReturnBy, html.Contains("id=\"returnBy\""));
        Assert.Equal(hasReturnBy, html.Contains("<span id=\"returnBy-hint\" class=\"hint\">Choose a date from today to a year from now.</span>"));
        Assert.Equal(hasReturnBy, html.Contains("aria-describedby=\"returnBy-hint returnBy-error\""));
        string returnBy = System.Text.RegularExpressions.Regex.Match(html, "<input id=\"returnBy\"[^>]*>").Value;
        Assert.Equal(hasReturnBy, returnBy.Contains("min=\"2026-07-02\""));
        Assert.Equal(hasReturnBy, returnBy.Contains("max=\"2027-07-02\""));
    }

    private const string Loans =
        """[{"id":"33333333-3333-3333-3333-333333333333","listingTitle":"Ladder","memberName":"Ally","dueOn":"2026-07-10","isOverdue":true},{"id":"77777777-7777-7777-7777-777777777777","listingTitle":"Drill","memberName":null,"dueOn":"2026-07-20","isOverdue":false}]""";

    [Theory]
    [InlineData(false, false, true, "Once Ally has it, both of you confirm it here.", "It changed hands", false)]
    [InlineData(false, true, true, "Ally says that it changed hands. Waiting for you to confirm.", "Confirm it changed hands", true)]
    [InlineData(true, false, true, "You said that it changed hands. Waiting for Ally to confirm.", "It hasn't changed hands yet", false)]
    [InlineData(false, true, false, "The return date has passed.", null, false)]
    public async Task Should_ShowWhoseConfirmationIsMissing(
        bool you, bool other, bool canConfirm, string message, string? button, bool requiresConfirmation)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others =
            {
                [ExchangeAddress] = WithHandover("Agreed", $"\"youConfirmed\":{Json(you)},\"otherConfirmed\":{Json(other)},\"canConfirm\":{Json(canConfirm)}")
            }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Contains(message, html);
        foreach (string name in new[] { "It changed hands", "Confirm it changed hands", "It hasn't changed hands yet" })
            Assert.Equal(name == button, html.Contains($">{name}</button>"));
        Assert.Equal(requiresConfirmation, html.Contains("<details class=\"prompt\">")
            && html.Contains("<summary class=\"btn btn-primary\">It changed hands</summary>")
            && html.Contains("This starts the loan until 10 July 2026, and it can't be cancelled any more."));
    }

    [Fact]
    public async Task Should_ExplainFinalHandoverCompletesProduceExchange_When_OtherMemberConfirmed()
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"").Replace("Item", "Produce"))
        {
            Others =
            {
                [ExchangeAddress] = WithHandover("Agreed", "\"youConfirmed\":false,\"otherConfirmed\":true,\"canConfirm\":true")
            }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Contains("<details class=\"prompt\">", html);
        Assert.Contains("<summary class=\"btn btn-primary\">It changed hands</summary>", html);
        Assert.Contains("This completes the exchange for good, and it can't be cancelled any more.", html);
        Assert.DoesNotContain("starts the loan", html);
        Assert.Contains(">Confirm it changed hands</button>", html);
        Assert.DoesNotContain(">It changed hands</button>", html);
    }

    [Theory]
    [InlineData(true, false, "Collect", "Waiting for Ally to agree", "Ally collects it from you")]
    [InlineData(false, false, "Deliver", "Ally suggests", "You bring it to Ally")]
    [InlineData(false, true, "Meet", "Agreed", "You meet somewhere")]
    public async Task Should_ShowWhenAndWhereToHandOver(bool isYours, bool isAgreed, string method, string heading, string how)
    {
        string plan = $$"""{"id":"77777777-7777-7777-7777-777777777777","isYours":{{Json(isYours)}},"method":"{{method}}","day":"2026-07-04","time":"18:30:00","place":"The <shed>","isAgreed":{{Json(isAgreed)}}}""";
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others = { [ExchangeAddress] = WithHandover("Agreed", $"\"handoverPlan\":{plan}") }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains("The &lt;shed&gt;", html);
        Assert.Contains($"<h3>{heading}</h3>", html);
        Assert.Contains($"<dd>{how}</dd>", html);
        Assert.Contains("<dd>4 July 2026 at 18:30</dd>", html);
        Assert.Equal(!isYours && !isAgreed, html.Contains(">That works</button>"));
        Assert.Contains("Suggest something else", html);
    }

    [Theory]
    [InlineData(true, "2026-07-12T10:00:00Z", "Until Ally says yes, the due date above still applies.", false, false)]
    [InlineData(true, "2026-07-21T10:00:00Z", "Ally didn't answer in time. You can ask for another day.", false, false)]
    [InlineData(false, "2026-07-12T10:00:00Z", "If you say no, it stays due back by 10 July 2026.", true, true)]
    [InlineData(false, "2026-07-21T10:00:00Z", "That day has passed, so you can't say yes any more.", false, true)]
    public async Task Should_ShowThatTheBorrowerAsksForMoreTime(
        bool isYours, string now, string message, bool canSayYes, bool canSayNo)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"")
            .Replace("\"isYours\":false", $"\"isYours\":{Json(isYours)}"))
        {
            Others = { [ExchangeAddress] = WithHandover("OnLoan", "\"dueOn\":\"2026-07-10\",\"isOverdue\":true,\"askedDueOn\":\"2026-07-20\"") }
        };
        (_, string html) = await GetAsync(
            api, RequestPath, Alice, clock: new FakeTimeProvider(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
        html = WebUtility.HtmlDecode(html);

        Assert.Contains(message, html);
        Assert.Contains(isYours ? "You asked to keep it until 20 July 2026." : "Ally asks to keep it until 20 July 2026", html);
        Assert.Equal(canSayYes, html.Contains(">Yes, until 20 July 2026</button>"));
        Assert.Equal(canSayNo, html.Contains(">No, keep the due date</button>"));
        Assert.Equal(isYours, html.Contains(">Ask Ally</button>"));
    }

    [Theory]
    [InlineData(true, false, "You borrowed this from Ally.", "Return it to Ally by the end of that day.")]
    [InlineData(true, true, "You borrowed this from Ally.", "Until then, you can't ask for anything else.")]
    [InlineData(false, false, "You lent this to Ally.", "Ally returns it to you by the end of that day.")]
    [InlineData(false, true, "You lent this to Ally.", "Ally can't ask for anything else until it is back.")]
    public async Task Should_ShowTheLoanAndOfferNoCancelling_When_ItChangedHands(
        bool isYours, bool isOverdue, string message, string explanation)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"")
            .Replace("\"isYours\":false", $"\"isYours\":{Json(isYours)}"))
        {
            Others =
            {
                [ExchangeAddress] = WithHandover("OnLoan", $"\"youConfirmed\":true,\"otherConfirmed\":true,\"dueOn\":\"2026-07-10\",\"isOverdue\":{Json(isOverdue)}")
            }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Contains($"<strong>{message}</strong>", html);
        Assert.Contains(explanation, html);
        Assert.Contains($"{(isOverdue ? "Overdue" : "On loan")}. Due back by 10 July 2026", html);
        Assert.Equal(isOverdue, html.Contains("card urgent"));
        Assert.Contains("can't be cancelled any more", html);
        Assert.Contains(">Send message</button>", html);
        Assert.DoesNotContain("Cancel for good", html);
        Assert.DoesNotContain("Send proposal", html);
    }

    [Fact]
    public async Task Should_OfferOnlyAReview_When_ProduceWasCollected()
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"").Replace("Item", "Produce"))
        {
            Others = { [ExchangeAddress] = WithHandover("Completed", "\"youConfirmed\":true,\"otherConfirmed\":true") }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains("<strong>Ally collected this.</strong>", html);
        Assert.Contains("<h3>Agreed</h3>", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "class=\"form-stack\""));
        Assert.Contains(">Publish review</button>", html);
        Assert.DoesNotContain("ended this", html);
    }

    [Fact]
    public async Task Should_ListLoansAndExplainWhatOverdueMeans()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}") { Others = { ["/api/v1/loans"] = Loans } };
        (_, string html) = await GetAsync(api, "/Borrowed", Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Contains("You can't ask for anything else until you do.", html);
        Assert.Contains("From Ally", html);
        Assert.Contains("From a former member", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<strong class=\"overdue\">"));
        Assert.True(html.LastIndexOf(">Ladder</a>", StringComparison.Ordinal) < html.IndexOf(">Drill</a>", StringComparison.Ordinal));
        Assert.Contains("Due back by 20 July 2026", html);
    }

    [Theory]
    [InlineData(ListingPath, "Ask to borrow</a>")]
    [InlineData("/requests/new?listing=11111111-1111-1111-1111-111111111111", "Send request")]
    public async Task Should_AskForTheOverdueItemFirst_When_AMemberWantsSomethingElse(string path, string form)
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false"))
        {
            Others = { ["/api/v1/loans"] = Loans, ["/api/v1/requests"] = "[]" }
        };
        (_, string html) = await GetAsync(api, path, Alice);

        Assert.Contains("Return your overdue item", html);
        Assert.Contains($"href=\"{RequestPath}\"", html);
        Assert.DoesNotContain(form, html);
        Assert.DoesNotContain(">Drill</a>", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_MarkAListingOnLoan(bool isYours)
    {
        const string onLoan = "\"isAvailable\":false,\"isPromised\":true,\"isOnLoan\":true";
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isAvailable\":true", onLoan)
            .Replace("\"isYours\":true", $"\"isYours\":{Json(isYours)}"))
        {
            Others = { ["/api/v1/requests"] = "[]", ["/api/v1/listings/nearby"] = NearbyListings.Replace("\"distanceKm\"", "\"isOnLoan\":true,\"distanceKm\"") }
        };
        (_, string html) = await GetAsync(api, ListingPath, Alice);
        (_, string search) = await GetAsync(api, "/listings?place=Cork", Alice);

        Assert.Contains("On loan.", html);
        Assert.Contains("<strong>On loan</strong>", search);
        Assert.Equal(isYours, WebUtility.HtmlDecode(html).Contains("you can't delete it or change whether it is available"));
        foreach (string text in new[] { "Delete for good", "Mark available", "Mark unavailable", "Ask to borrow</a>" })
            Assert.DoesNotContain(text, html);
    }

    [Theory]
    [InlineData(false, "It's back")]
    [InlineData(true, null)]
    public async Task Should_LetOnlyTheOwnerConfirmAReturnOrGiveMoreTime(bool isYours, string? button)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"")
            .Replace("\"isYours\":false", $"\"isYours\":{Json(isYours)}"))
        {
            Others = { [ExchangeAddress] = WithHandover("OnLoan", "\"dueOn\":\"2026-07-10\",\"isOverdue\":true") }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Equal(button is not null, html.Contains(">It's back</button>"));
        Assert.Equal(button is not null, html.Contains(">Change the due date</button>"));
        Assert.DoesNotContain("Publish review", html);
    }

    private const string Review =
        """{"rating":4,"comment":"Kind <b>","authorName":"Bobby","createdAtUtc":"2026-07-12T10:00:00+00:00","editedAtUtc":null}""";

    [Theory]
    [InlineData(false, "Publish review")]
    [InlineData(true, "Save changes")]
    public async Task Should_ShowBothReviewsAndOneForm_When_TheExchangeHasCompleted(bool isReviewed, string button)
    {
        string review = Review.Replace("\"Bobby\"", "null");
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others =
            {
                [ExchangeAddress] = WithHandover(
                    "Completed", "\"returnedAtUtc\":\"2026-07-10T10:00:00+00:00\"" + (isReviewed ? $",\"yourReview\":{review},\"theirReview\":{review}" : ""))
            }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains("Ally returned this. It was confirmed on 10 July at 11:00.", html);
        Assert.Contains($">{button}</button>", html);
        Assert.Equal(isReviewed, html.Contains("What Ally wrote about you"));
        Assert.Equal(isReviewed, html.Contains("What you wrote about Ally"));
        Assert.Equal(isReviewed, html.Contains("<option value=\"4\" selected=\"selected\">4, good</option>"));
        Assert.Equal(isReviewed ? 3 : 0, System.Text.RegularExpressions.Regex.Count(html, "Kind &lt;b&gt;"));
    }

    [Theory]
    [InlineData("""{"summary":null,"reviews":[],"hasMore":false}""", "No reviews or vouches yet.")]
    [InlineData($$"""{"summary":{"count":1,"average":4},"reviews":[{{Review}}],"hasMore":true}""", "Rated 4 out of 5 in 1 review. No vouches yet.")]
    public async Task Should_ShowReviewsOnAProfile(string reviews, string summary)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/listings"] = """{"listings":[],"hasMore":false}""", ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] = reviews }
        };
        (_, string html) = await GetAsync(api, "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77", "bob|api||Bobby");

        Assert.Contains(summary, html);
        Assert.Equal(summary.StartsWith("Rated"), html.Contains("Kind &lt;b&gt;") && html.Contains("Bobby, 12 July at 11:00") && html.Contains(">Older</a>"));
        Assert.DoesNotContain("role=\"alert\"", html);
    }

    [Fact]
    public async Task Should_PaginateListingsIndependentlyFromReviews_When_ViewingAProfile()
    {
        const string listings =
            """{"listings":[{"id":"11111111-1111-1111-1111-111111111111","kind":"Item","title":"Ladder","area":"Cork","isAvailable":true,"isOnLoan":false,"hasExpired":false,"photoId":"22222222-2222-2222-2222-222222222222"}],"hasMore":true}""";
        string reviews = $$"""{"summary":{"count":12,"average":4},"reviews":[{{Review}}],"hasMore":true}""";
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/listings"] = listings,
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] = reviews
            }
        };

        (HttpStatusCode status, string html) = await GetAsync(api, $"{ProfilePath}?listingsPage=2&pageNumber=3", "bob|api||Bobby");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("GET /api/v1/listings?memberId=0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77&page=2", api.Requests);
        Assert.Contains("GET /api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews?page=3", api.Requests);
        Assert.Contains("aria-label=\"Listing pages\"", html);
        Assert.Contains($"href=\"{ProfilePath}?listingsPage=1&amp;pageNumber=3\">Newer</a>", html);
        Assert.Contains($"href=\"{ProfilePath}?listingsPage=3&amp;pageNumber=3\">Older</a>", html);
        Assert.Contains("aria-label=\"Review pages\"", html);
        Assert.Contains($"href=\"{ProfilePath}?pageNumber=2&amp;listingsPage=2\">Newer</a>", html);
        Assert.Contains($"href=\"{ProfilePath}?pageNumber=4&amp;listingsPage=2\">Older</a>", html);
    }

    [Theory]
    [InlineData("?listingsPage=0", 1)]
    [InlineData("?listingsPage=5000", 1000)]
    public async Task Should_ClampListingsPage_When_OutOfRangeOnProfile(string query, int expectedPage)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/listings"] = """{"listings":[],"hasMore":false}""",
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] = """{"summary":null,"reviews":[],"hasMore":false}"""
            }
        };

        (HttpStatusCode status, _) = await GetAsync(api, ProfilePath + query, "bob|api||Bobby");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"GET /api/v1/listings?memberId=0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77&page={expectedPage}", api.Requests);
    }

    [Fact]
    public async Task Should_ShowOnlyTheSummaryOfReviews_When_AVisitorBrowses()
    {
        const string summary = "\"reviews\":{\"count\":2,\"average\":4.5},";
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isAvailable\"", summary + "\"isAvailable\""))
        {
            Others = { ["/api/v1/listings/nearby"] = NearbyListings.Replace("\"distanceKm\"", summary + "\"distanceKm\"") }
        };
        (_, string html) = await GetAsync(api, ListingPath, user: null);
        (_, string search) = await GetAsync(api, "/listings?place=Cork", user: null);

        Assert.Contains("Rated 4.5 out of 5 in 2 reviews.", html);
        Assert.Contains("Rated 4.5 out of 5 in 2 reviews<", search);
        Assert.DoesNotContain(api.Requests, request => request.Contains("/members/"));
    }

    private const string ClaimPath = "/claims/88888888-8888-8888-8888-888888888888";

    private const string Claim =
        """{"id":"88888888-8888-8888-8888-888888888888","exchangeId":"33333333-3333-3333-3333-333333333333","listingTitle":"Ladder","isYours":false,"memberName":"Ally","kind":"Damaged","status":"Waiting","raisedAtUtc":"2026-07-01T23:30:00+00:00","answerByUtc":"2026-07-08T23:30:00+00:00","wanted":"Mend it <b>","wantedId":"99999999-9999-9999-9999-999999999999","closedAtUtc":null,"statements":[{"isYours":false,"text":"A rung broke <i>","sentAtUtc":"2026-07-01T23:30:00+00:00","isDeleted":false,"photoIds":["aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"]}]}""";

    [Theory]
    [InlineData(false, "Waiting", "Ally is waiting for your answer.", "Accept for good,Send your side")]
    [InlineData(false, "Disputed", "You disagreed.", "Accept for good")]
    [InlineData(false, "Settled", "You and Ally settled this on 3 July at 11:00.", "")]
    [InlineData(true, "Waiting", "Waiting for Ally to answer.", "Change what you ask for,Withdraw it")]
    [InlineData(true, "Disputed", "Ally disagrees.", "Change what you ask for,Withdraw it")]
    [InlineData(true, "Withdrawn", "You withdrew this claim on 3 July at 11:00.", "")]
    public async Task Should_ShowHowAClaimStandsAndWhatCanBeDone(bool isYours, string status, string message, string buttons)
    {
        string claim = Claim.Replace("\"isYours\":false,\"memberName\"", $"\"isYours\":{Json(isYours)},\"memberName\"")
            .Replace("\"Waiting\"", $"\"{status}\"");
        bool isOpen = buttons.Length > 0;
        if (!isOpen)
            claim = claim.Replace("\"closedAtUtc\":null", "\"closedAtUtc\":\"2026-07-03T10:00:00+00:00\"");
        using var api = new StubApi(HttpStatusCode.OK, claim);
        (HttpStatusCode answer, string html) = await GetAsync(api, ClaimPath, Alice);

        Assert.Equal(HttpStatusCode.OK, answer);
        Assert.Contains($"<strong>{message}</strong>", html);
        Assert.Contains("A rung broke &lt;i&gt;", html);
        Assert.Contains("Mend it &lt;b&gt;", html);
        Assert.Contains($"src=\"{ClaimPath}/photos/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"", html);
        Assert.Equal(status == "Waiting", html.Contains("Without an answer by 9 July at 00:30, a moderator can decide."));
        foreach (string name in new[] { "Accept for good", "Send your side", "Change what you ask for", "Withdraw it" })
            Assert.Equal(buttons.Split(',').Contains(name), html.Contains($">{name}</button>"));
        Assert.Equal(isOpen && !isYours, WebUtility.HtmlDecode(html).Contains("coop-market can't make anyone pay"));
    }

    [Theory]
    [InlineData(true, "BorrowerResponsible", "Ally is responsible")]
    [InlineData(false, "BorrowerResponsible", "you are responsible")]
    [InlineData(true, "OwnerAtFault", "you are at fault")]
    [InlineData(false, "OwnerAtFault", "Ally is at fault")]
    [InlineData(true, "Nobody", "nobody is at fault")]
    public async Task Should_ShowADecisionWithTheReasonAndWhereToObject(bool isYours, string decision, string message)
    {
        using var api = new StubApi(HttpStatusCode.OK, Claim
            .Replace("\"isYours\":false,\"memberName\"", $"\"isYours\":{Json(isYours)},\"memberName\"").Replace("\"Waiting\"", "\"Decided\"")
            .Replace("\"closedAtUtc\":null", $"\"closedAtUtc\":\"2026-07-03T10:00:00+00:00\",\"decision\":\"{decision}\",\"reason\":\"Old <crack>\",\"contactEmail\":\"help@example.com\""));
        (_, string html) = await GetAsync(api, ClaimPath, Alice);

        Assert.Contains($"<strong>A moderator decided this on 3 July at 11:00: {message}.</strong>", html);
        Assert.Contains("Old &lt;crack&gt;", html);
        Assert.Contains("href=\"mailto:help@example.com\"", html);
        Assert.Equal(decision != "Nobody", html.Contains("shows for 2 years"));
        Assert.DoesNotContain("<textarea", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_AskOnlyTheRightMemberForAnAnswer(bool isForYou)
    {
        string question = $$"""{"id":"77777777-7777-7777-7777-777777777777","isForYou":{{Json(isForYou)}},"text":"Since when? <b>","askedAtUtc":"2026-07-03T10:00:00+00:00","answerByUtc":"2026-07-10T10:00:00+00:00","answer":null}""";
        using var api = new StubApi(HttpStatusCode.OK, Claim.Replace("\"Waiting\"", $"\"Disputed\",\"questions\":[{question}]"));
        (_, string html) = await GetAsync(api, ClaimPath, Alice);

        Assert.Contains("Since when? &lt;b&gt;", html);
        Assert.Contains(isForYou ? "Waiting for your answer." : "Waiting for Ally to answer.", html);
        Assert.Equal(isForYou, html.Contains(">Send answer</button>"));
    }

    private const string ClaimCase =
        """{"claim":{"id":"88888888-8888-8888-8888-888888888888","listingTitle":"Ladder","ownerName":"Ally","borrowerName":"Bobby","kind":"Damaged","status":"Disputed","raisedAtUtc":"2026-07-01T23:30:00+00:00","decidableAtUtc":"2026-07-01T23:30:00+00:00","closedAtUtc":null,"decision":null},"ownerId":"11111111-1111-1111-1111-111111111111","borrowerId":"22222222-2222-2222-2222-222222222222","wanted":"Mend it <b>","askableAtUtc":"2026-07-01T23:30:00+00:00","steps":1,"reason":null,"decidedBy":null,"loan":{"status":"OnLoan","inReturn":"Eggs","returnBy":"2026-07-10","agreedAtUtc":"2026-07-01T10:00:00+00:00","handedOverAtUtc":"2026-07-01T11:00:00+00:00","dueOn":"2026-07-12","returnedAtUtc":null},"statements":[{"by":"Owner","text":"A rung broke <i>","sentAtUtc":"2026-07-01T23:30:00+00:00","isDeleted":false,"photoIds":["aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"]}],"questions":[],"readings":[{"accountId":"mod-7","atUtc":"2026-07-02T10:00:00+00:00"}]}""";

    [Theory]
    [InlineData("2026-07-02T12:00:00Z", true)]
    [InlineData("2026-07-01T12:00:00Z", false)]
    public async Task Should_LetAModeratorDecideOnlyOnceItIsTime(string now, bool canDecide)
    {
        using var api = new StubApi(HttpStatusCode.OK, ClaimCase);
        (HttpStatusCode status, string html) = await GetAsync(
            api, "/moderation" + ClaimPath, "mod|api", clock: new FakeTimeProvider(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("A rung broke &lt;i&gt;", html);
        Assert.Contains("Mend it &lt;b&gt;", html);
        Assert.Contains("Bobby hasn't given their side.", html);
        Assert.Contains($"src=\"/moderation{ClaimPath}/photos/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"", html);
        Assert.Contains("12 July 2026", html);
        Assert.Contains("by account mod-7", html);
        Assert.Contains(">Read the conversation</button>", html);
        Assert.Equal(canDecide, html.Contains(">Close the claim</button>") && html.Contains(">Send question</button>"));
        Assert.Equal(!canDecide, html.Contains("You can decide from 2 July at 00:30"));
    }

    [Fact]
    public async Task Should_ListClaimsForAModerator()
    {
        string claim = ClaimCase[(ClaimCase.IndexOf(':') + 1)..(ClaimCase.IndexOf('}') + 1)];
        using var api = new StubApi(HttpStatusCode.OK, $$"""{"claims":[{{claim}}],"hasMore":false}""");
        (_, string html) = await GetAsync(api, "/moderation/claims", "mod|api");

        Assert.Contains($"href=\"/moderation{ClaimPath}\">Ladder</a>", html);
        Assert.Contains("Ally says that Bobby damaged it.", html);
        Assert.Contains("Ready to decide", html);
    }

    [Theory]
    [InlineData(1, "1 dispute decided against this member, December 2026.")]
    [InlineData(2, "2 disputes decided against this member, the last in December 2026.")]
    public async Task Should_ShowDecidedDisputesOnAProfile(int count, string line)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/listings"] = "[]",
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] =
                    $$$"""{"summary":null,"reviews":[],"hasMore":false,"disputes":{"count":{{{count}}},"latestAtUtc":"2026-12-24T10:00:00+00:00"}}"""
            }
        };
        (_, string html) = await GetAsync(api, "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77", "bob|api||Bobby");

        Assert.Contains(line, html);
    }

    [Theory]
    [InlineData("OnLoan", true, true, true)]
    [InlineData("OnLoan", false, false, false)]
    [InlineData("Completed", true, false, false)]
    [InlineData("NotReturned", false, false, false)]
    public async Task Should_OfferAClaimBesideTheOtherChoicesForALoan(string status, bool canClaim, bool isOverdue, bool canGiveUp)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others =
            {
                [ExchangeAddress] = WithHandover(
                    status, $"\"dueOn\":\"2026-07-10\",\"isOverdue\":{Json(isOverdue)},\"canGiveUp\":{Json(canGiveUp)},\"possibleClaims\":[{(canClaim ? "\"Damaged\"" : "")}]")
            }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Equal(canClaim, html.Contains("href=\"/claims/new/33333333-3333-3333-3333-333333333333\">Raise a claim</a>"));
        Assert.Equal(status == "OnLoan", html.Contains(">It's back</button>") && html.Contains(">Change the due date</button>"));
        Assert.Equal(canGiveUp, html.Contains(">Close the loan without a return</button>"));
        Assert.Equal(status != "OnLoan", html.Contains(">Publish review</button>"));
        Assert.Equal(status == "NotReturned", html.Contains("You lent this to Ally, and it wasn't returned."));
    }

    [Fact]
    public async Task Should_ShowAnOpenClaimWithTheLoan_And_HoldBackReviews()
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others = { [ExchangeAddress] = WithHandover("Completed", $"\"claims\":[{Claim}]") }
        };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains($"href=\"{ClaimPath}\">Answer this claim</a>", html);
        Assert.Contains("A rung broke &lt;i&gt;", html);
        Assert.Contains("You can write or change a review once the claim is closed.", html);
        Assert.DoesNotContain("Publish review", html);
        Assert.Contains(">Send message</button>", html);
    }

    [Theory]
    [InlineData("\"Damaged\",\"NotReturned\"", true)]
    [InlineData("", false)]
    public async Task Should_OfferOnlyTheClaimsThatFit(string possible, bool isOffered)
    {
        using var api = new StubApi(HttpStatusCode.OK, Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\""))
        {
            Others = { [ExchangeAddress] = WithHandover("OnLoan", $"\"possibleClaims\":[{possible}]") }
        };
        (_, string html) = await GetAsync(api, "/claims/new/33333333-3333-3333-3333-333333333333", Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.Equal(isOffered, html.Contains("value=\"Damaged\"") && html.Contains("Ally hasn't returned it") && html.Contains("It can't make anyone pay."));
        Assert.DoesNotContain("Ally lost it", html);
        Assert.Equal(!isOffered, html.Contains("You can't raise a claim about this loan now."));
    }

    private static string WithHandover(string status, string details) =>
        Exchange.Replace("Arranging", status).Replace("\"agreed\":null", "\"agreed\":" + Terms).Replace("\"messages\"", details + ",\"messages\"");

    private static string Json(bool value) => value ? "true" : "false";

    [Fact]
    public async Task Should_ExplainAPromisedListingToItsOwner()
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isAvailable\":true", "\"isAvailable\":false,\"isPromised\":true"));
        (_, string html) = await GetAsync(api, ListingPath, Alice);

        Assert.Contains("Promised to someone", html);
        Assert.Contains("You agreed terms with someone", html);
        Assert.DoesNotContain("Delete for good", html);
        Assert.DoesNotContain("Mark available", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "Request not found")]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Redirect, "")]
    [InlineData(null, HttpStatusCode.ServiceUnavailable, "role=\"alert\"")]
    public async Task Should_Explain_When_ARequestCannotBeShown(HttpStatusCode? answer, HttpStatusCode expected, string message)
    {
        using var api = new StubApi(answer, "");
        (HttpStatusCode status, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Equal(expected, status);
        Assert.Contains(message, html);
    }

    [Fact]
    public async Task Should_SaySoInsteadOfTheForm_When_TheListingIsNoLongerAvailable()
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false")
            .Replace("\"isAvailable\":true", "\"isAvailable\":false"));
        (_, string html) = await GetAsync(api, "/requests/new?listing=11111111-1111-1111-1111-111111111111", Alice);

        Assert.Contains("Ladder is no longer available", html);
        Assert.DoesNotContain("Send request", html);
    }

    [Fact]
    public async Task Should_PrefetchUnseenAlertsConcurrentlyWithPageHandler_When_CacheMisses()
    {
        var profileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unseenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/alerts/unseen"] = """{"count":2}""" },
            OnRequestAsync = async (request, cancellationToken) =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path == "/api/v1/members/me")
                {
                    profileStarted.TrySetResult();
                    await unseenStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                }
                else if (path == "/api/v1/alerts/unseen")
                {
                    unseenStarted.TrySetResult();
                    await profileStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                }
            }
        };

        string html = await GetHomePageAsync(api, Alice);

        Assert.True(profileStarted.Task.IsCompletedSuccessfully);
        Assert.True(unseenStarted.Task.IsCompletedSuccessfully);
        Assert.Matches("<summary class=\"btn btn-secondary notifications-trigger\">\\s*Notifications\\s*<span class=\"count\">2<span class=\"sr-only\"> new</span></span>\\s*</summary>", html);
    }

    [Fact]
    public async Task Should_CacheUnseenAlertsPerMemberWithinTtl_When_NavigatingBetweenPages()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        string unseenResponse = """{"count":4}""";
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/places"] = "[\"Cork\"]",
                ["/api/v1/listings/nearby"] = NearbyListings
            },
            ResponseFor = request => request.RequestUri!.AbsolutePath == "/api/v1/alerts/unseen" ? unseenResponse : null
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);

        using HttpClient aliceClient = CreateClient(factory, Alice);
        string homeHtml = await (await aliceClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">4<span class=\"sr-only\"> new</span></span>", homeHtml);
        Assert.Equal(1, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));

        // Second navigation within TTL reuses the cached count with zero extra unseen calls.
        unseenResponse = """{"count":9}""";
        string browseHtml = await (await aliceClient.GetAsync("/Listings")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">4<span class=\"sr-only\"> new</span></span>", browseHtml);
        Assert.Equal(1, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));

        // A different authenticated member has an isolated cache key.
        unseenResponse = """{"count":1}""";
        using HttpClient bobClient = CreateClient(factory, "bob|api||Bob");
        string bobHtml = await (await bobClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">1<span class=\"sr-only\"> new</span></span>", bobHtml);
        Assert.Equal(2, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));

        // Advancing past the TTL triggers a fresh fetch for Alice.
        unseenResponse = """{"count":7}""";
        clock.Advance(UnseenAlerts.CacheDuration + TimeSpan.FromSeconds(1));
        string refreshedHtml = await (await aliceClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">7<span class=\"sr-only\"> new</span></span>", refreshedHtml);
        Assert.Equal(3, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));
    }

    [Fact]
    public async Task Should_RefreshCachedUnseenAlerts_When_BrowserReloadsPage()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        string unseenResponse = """{"count":0}""";
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/places"] = "[\"Cork\"]",
                ["/api/v1/listings/nearby"] = NearbyListings
            },
            ResponseFor = request => request.RequestUri!.AbsolutePath == "/api/v1/alerts/unseen" ? unseenResponse : null
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);

        using HttpClient client = CreateClient(factory, Alice);
        string initialHtml = await (await client.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<span class=\"count\">", initialHtml);
        Assert.Equal(1, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));

        // A browser reload sends Cache-Control: max-age=0 and must bypass the cached count within TTL.
        unseenResponse = """{"count":2}""";
        using var reloadRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        reloadRequest.Headers.TryAddWithoutValidation("Cache-Control", "max-age=0");
        string reloadedHtml = await (await client.SendAsync(reloadRequest)).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">2<span class=\"sr-only\"> new</span></span>", reloadedHtml);
        Assert.Equal(2, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));

        // Subsequent normal navigation within TTL reuses the refreshed count without another API call.
        unseenResponse = """{"count":5}""";
        string nextHtml = await (await client.GetAsync("/Listings")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">2<span class=\"sr-only\"> new</span></span>", nextHtml);
        Assert.Equal(2, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));

        // A hard reload sends Cache-Control: no-cache and also refreshes the count.
        using var hardReloadRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        hardReloadRequest.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        string hardReloadedHtml = await (await client.SendAsync(hardReloadRequest)).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">5<span class=\"sr-only\"> new</span></span>", hardReloadedHtml);
        Assert.Equal(3, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));
    }

    [Fact]
    public async Task Should_InvalidateCachedUnseenAlertsAndFetchPostSeenCount_When_ActivityMarksAlertsSeen()
    {
        string unseenResponse = """{"count":3}""";
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/alerts"] =
                    """{"urgent":[],"alerts":[{"id":"44444444-4444-4444-4444-444444444440","kind":"RequestReceived","subjectId":"33333333-3333-3333-3333-333333333333","title":"Ladder","actorName":"Bobby","createdAtUtc":"2026-07-01T10:00:00+00:00","isSeen":false}],"hasMore":false}""",
                ["/api/v1/requests"] = "[]",
                ["/api/v1/me"] = """{"roles":[]}"""
            },
            ResponseFor = request => request.RequestUri!.AbsolutePath == "/api/v1/alerts/unseen" ? unseenResponse : null
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        // Prime Alice's cache with count = 3.
        string homeHtml = await (await client.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">3<span class=\"sr-only\"> new</span></span>", homeHtml);
        int requestCountBeforeActivity = api.Requests.Count;

        // Opening /Activity marks the alert seen, invalidates the cache, and fetches the post-seen count.
        unseenResponse = """{"count":1}""";
        string activityHtml = await (await client.GetAsync("/Activity")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">1<span class=\"sr-only\"> new</span></span>", activityHtml);

        List<string> activityRequests = api.Requests.Skip(requestCountBeforeActivity).ToList();
        int seenIndex = activityRequests.FindIndex(r => r.StartsWith("POST /api/v1/alerts/seen", StringComparison.Ordinal));
        int unseenIndex = activityRequests.FindIndex(r => r == "GET /api/v1/alerts/unseen");
        Assert.True(seenIndex >= 0 && unseenIndex > seenIndex);

        // Subsequent page renders the refreshed cached count without another unseen call.
        int unseenCallsAfterActivity = api.Requests.Count(r => r == "GET /api/v1/alerts/unseen");
        string nextHomeHtml = await (await client.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">1<span class=\"sr-only\"> new</span></span>", nextHomeHtml);
        Assert.Equal(unseenCallsAfterActivity, api.Requests.Count(r => r == "GET /api/v1/alerts/unseen"));
    }

    [Fact]
    public async Task Should_NotPrefetchUnseenAlerts_When_PostRequestRedirects()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/places"] = "[\"Cork\"]" }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock);
        using HttpClient client = CreateClient(factory, Alice);

        // Load the form to obtain a valid antiforgery cookie and token, then expire the unseen cache.
        using HttpResponseMessage getForm = await client.GetAsync("/members/location");
        string formHtml = await getForm.Content.ReadAsStringAsync();
        Match tokenMatch = Regex.Match(formHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(tokenMatch.Success);

        clock.Advance(UnseenAlerts.CacheDuration + TimeSpan.FromSeconds(1));
        int requestsBeforePost = api.Requests.Count;

        using var post = new HttpRequestMessage(HttpMethod.Post, "/members/location")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Place"] = "Cork",
                ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
            })
        };
        if (getForm.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
            post.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));

        using HttpResponseMessage postResponse = await client.SendAsync(post);

        Assert.Equal(HttpStatusCode.Redirect, postResponse.StatusCode);
        Assert.DoesNotContain(api.Requests.Skip(requestsBeforePost), r => r == "GET /api/v1/alerts/unseen");
    }

    [Fact]
    public async Task Should_FallbackToNoBadgeAndNotCache_When_UnseenAlertsTimesOut()
    {
        bool hangUnseen = true;
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others = { ["/api/v1/alerts/unseen"] = """{"count":5}""" },
            OnRequestAsync = async (request, cancellationToken) =>
            {
                if (hangUnseen && request.RequestUri!.AbsolutePath == "/api/v1/alerts/unseen")
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, Alice);

        using HttpResponseMessage first = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        string firstHtml = await first.Content.ReadAsStringAsync();
        Assert.Matches("<summary class=\"btn btn-secondary notifications-trigger\">\\s*Notifications\\s*</summary>", firstHtml);
        Assert.DoesNotContain("class=\"count\"", firstHtml);

        // Timeout fallback must not poison the cache with 0.
        hangUnseen = false;
        string secondHtml = await (await client.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Matches("<span class=\"count\">5<span class=\"sr-only\"> new</span></span>", secondHtml);
    }

    [Fact]
    public async Task Should_ListEveryAlertAndMarkTheNewOnesSeen()
    {
        string[] kinds =
            ["RequestReceived", "RequestAccepted", "RequestDeclined", "RequestExpired", "ListingChanged", "ListingRemoved"];
        string alerts = string.Join(",", kinds.Select((kind, i) => Alert(kind, i, isSeen: i > 0)));
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/alerts"] = $$"""{"urgent":[{{Alert("RequestExpiring", 9, isSeen: true)}}],"alerts":[{{alerts}}],"hasMore":true}""",
                ["/api/v1/alerts/unseen"] = """{"count":3}""",
                ["/api/v1/requests"] = "[]",
                ["/api/v1/me"] = """{"roles":[]}"""
            }
        };
        (_, string html) = await GetAsync(api, "/Activity", Alice);
        html = WebUtility.HtmlDecode(html);

        Assert.True(html.IndexOf("Needs your attention soon", StringComparison.Ordinal) is > 0 and var top &&
                    top < html.IndexOf("What happened", StringComparison.Ordinal));
        foreach (string text in new[]
                 {
                     "Your request is about to close without an answer: Ladder", "Bobby asked for your listing: Ladder",
                     "Bobby said yes to your request: Ladder", "Bobby said no to your request: Ladder",
                     "Your request closed without an answer: Ladder", "Bobby changed a listing you asked for: Ladder",
                     "Bobby deleted a listing you asked for: Ladder"
                 })
            Assert.Contains($">{text}</a>", html);
        Assert.Contains($"href=\"{ListingPath}\"", html);
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Count(html, $"href=\"{RequestPath}\""));
        Assert.Contains(">Older</a>", html);
        Assert.Matches("<summary class=\"btn btn-secondary notifications-trigger\">\\s*Notifications\\s*<span class=\"count\">3<span class=\"sr-only\"> new</span></span>\\s*</summary>", html);
        Assert.Matches("aria-current=\"page\" href=\"/Activity\">See all</a>", html);

        // The count comes last, so it no longer includes what this page shows.
        Assert.Equal("GET /api/v1/alerts/unseen", api.Requests[^1]);
        Assert.Contains("POST /api/v1/alerts/seen {\"ids\":[\"44444444-4444-4444-4444-444444444440\"]}", api.Requests);
        Assert.DoesNotContain("role=\"alert\"", html);

        static string Alert(string kind, int i, bool isSeen) =>
            $$"""{"id":"44444444-4444-4444-4444-44444444444{{i}}","kind":"{{kind}}","subjectId":"{{(kind == "ListingChanged" ? ListingPath : RequestPath).Split('/')[2]}}","title":"Ladder","actorName":{{(kind.StartsWith("RequestExpir") ? "null" : "\"Bobby\"")}},"createdAtUtc":"2026-07-01T10:00:00+00:00","isSeen":{{(isSeen ? "true" : "false")}}}""";
    }

    [Theory]
    [InlineData("""{"identityAtUtc":"2027-03-02T23:30:00+00:00","addressAtUtc":null,"hasMoved":false}""", "Identity verified on 2 March 2027.", "Verified. ")]
    [InlineData("""{"identityAtUtc":null,"addressAtUtc":"2027-07-02T23:30:00+00:00","hasMoved":false}""", "Address verified on 3 July 2027.", "Verified. ")]
    [InlineData("""{"identityAtUtc":null,"addressAtUtc":"2027-03-02T10:00:00+00:00","hasMoved":true}""", "Verified (previous address) on 2 March 2027.", "Verified (previous address). ")]
    [InlineData("null", "Not yet verified.", null)]
    public async Task Should_ShowWhatWasVerified(string verification, string text, string? brief)
    {
        string property = $"\"verification\":{verification},";
        using var api = new StubApi(
            HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false").Replace("\"isAvailable\"", property + "\"isAvailable\""))
        {
            Others =
            {
                ["/api/v1/listings/nearby"] = NearbyListings.Replace("\"distanceKm\"", property + "\"distanceKm\""),
                ["/api/v1/requests"] = "[]"
            }
        };

        Assert.Contains(text, (await GetAsync(api, ListingPath, Alice)).Html);
        Assert.Contains(text, (await GetAsync(api, ListingPath, user: null)).Html);
        (_, string search) = await GetAsync(api, "/listings?place=Cork", user: null);
        Assert.Equal(brief is not null, search.Contains("Verified"));
        Assert.Contains(brief ?? "Lent by", search);
    }

    private const string VerificationId = "66666666-6666-6666-6666-666666666666";

    [Theory]
    [InlineData("null", "null", "Get verified</a>", null)]
    [InlineData("Pending", "null", "Withdraw and delete it</button>", "Get verified</a>")]
    [InlineData("Rejected", "null", "Blurred &lt;b&gt;", "Withdraw")]
    [InlineData("Expired", "null", "Nobody checked your evidence within 30 days", "Withdraw")]
    [InlineData("Approved", """{"identityAtUtc":null,"addressAtUtc":"2027-03-02T10:00:00+00:00","hasMoved":true}""", "Verify your new address</a>", "Withdraw")]
    public async Task Should_ShowMembersHowTheirVerificationStands(string status, string summary, string text, string? missing)
    {
        string latest = status == "null"
            ? "null"
            : $$"""{"id":"{{VerificationId}}","kind":"Address","status":"{{status}}","sentAtUtc":"2027-03-01T10:00:00+00:00","reason":{{(status == "Rejected" ? "\"Blurred <b>\"" : "null")}},"hasMoved":false}""";
        using var api = new StubApi(HttpStatusCode.OK, Profile.Replace("{\"id\"", "{\"isYou\":true,\"id\""))
        {
            Others =
            {
                ["/api/v1/listings"] = """{"listings":[],"hasMore":false}""",
                ["/api/v1/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/reviews"] = """{"summary":null,"reviews":[],"hasMore":false}""",
                ["/api/v1/members/me/verifications"] = $$"""{"summary":{{summary}},"area":"Cork, Co. Cork","latest":{{latest}}}"""
            }
        };
        (_, string profile) = await GetAsync(api, ProfilePath, Alice);
        (_, string form) = await GetAsync(api, "/members/verify", Alice);

        Assert.Contains(text, profile);
        Assert.DoesNotContain("role=\"alert\"", profile);
        if (missing is not null)
            Assert.DoesNotContain(missing, profile);
        if (status is "Rejected" or "Expired")
        {
            Assert.Contains("Try verifying again</a>", profile);
            Assert.DoesNotContain(">Try again</a>", profile);
        }
        Assert.Equal(status != "Pending", form.Contains(">Send for checking</button>"));
        Assert.Equal(status is "Pending" or "Rejected" or "Expired", form.Contains(text));
        Assert.DoesNotContain("href=\"/members/verify\"", form);
    }

    [Theory]
    [InlineData("/verifications", HttpStatusCode.Redirect)]
    [InlineData("/verifications/" + VerificationId, HttpStatusCode.Redirect)]
    [InlineData("/verifications/" + VerificationId + "/pictures/" + VerificationId, HttpStatusCode.NotFound)]
    public async Task Should_RefuseEvidence_When_TheApiDoes(string path, HttpStatusCode expected)
    {
        using var api = new StubApi(HttpStatusCode.Forbidden, "");

        Assert.Equal(expected, (await GetAsync(api, path, Alice)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(api, path, user: null)).Status);
    }

    [Theory]
    [InlineData("Pending", true)]
    [InlineData("Approved", false)]
    public async Task Should_ShowAdministratorsTheEvidenceOnlyWhileItWaits(string status, bool isShown)
    {
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"id":"{{VerificationId}}","memberId":"{{VerificationId}}","memberName":"Ally","fullName":{{(isShown ? "\"Alice <b>\"" : "null")}},"kind":"Address","place":"Cork, Co. Cork","hasMoved":false,"isNewAddress":true,"sentAtUtc":"2027-03-01T10:00:00+00:00","status":"{{status}}","decidedAtUtc":null,"reason":null,"pictureIds":[{{(isShown ? $"\"{VerificationId}\"" : "")}}]}""")
        {
            Others = { ["/api/v1/verifications"] = $$"""{"waiting":[{"id":"{{VerificationId}}","memberName":"Ally","kind":"Address","place":"Cork, Co. Cork","isNewAddress":true,"sentAtUtc":"2027-03-01T10:00:00+00:00","isLate":true}],"hasMore":false}""" }
        };
        (_, string html) = await GetAsync(api, $"/verifications/{VerificationId}", Alice);
        (_, string queue) = await GetAsync(api, "/verifications", Alice);

        Assert.Equal(isShown, html.Contains("Alice &lt;b&gt;"));
        Assert.Equal(isShown, html.Contains($"<img src=\"/verifications/{VerificationId}/pictures/{VerificationId}\""));
        Assert.Equal(isShown, html.Contains(">Approve</button>"));
        Assert.Contains("New address, Cork, Co. Cork", queue);
        Assert.Contains("Waiting for more than 3 days", queue);
    }

    private const string CaseId = "55555555-5555-5555-5555-555555555555";

    private const string Case =
        $$"""{"id":"{{CaseId}}","subjectType":"Listing","subjectId":"11111111-1111-1111-1111-111111111111","title":"Ladder <b>","memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","memberName":"Ally","severity":"High","openedAtUtc":"2020-07-01T10:00:00+00:00","outcome":null,"closedAtUtc":null,"reports":[{"reporterName":"Bobby","reason":"Unsafe","details":"It wobbles <i>","reportedAtUtc":"2020-07-01T10:00:00+00:00"},{"reporterName":null,"reason":"Unsafe","details":"It broke","reportedAtUtc":"2020-07-02T10:00:00+00:00"}]}""";

    [Theory]
    [InlineData("Moderator", true)]
    [InlineData("SysAdmin", true)]
    [InlineData("Editor", false)]
    public async Task Should_LinkToTheReportsOnlyForModerators(string role, bool isLinked)
    {
        using var api = new StubApi(HttpStatusCode.OK, "[]")
        {
            Others =
            {
                ["/api/v1/me"] = $$"""{"sub":"alice","roles":["{{role}}"]}""",
                ["/api/v1/alerts"] = """{"urgent":[],"alerts":[],"hasMore":false}""",
                ["/api/v1/alerts/unseen"] = """{"count":0}"""
            }
        };
        (_, string html) = await GetAsync(api, "/Activity", Alice);

        Assert.Equal(isLinked, html.Contains("href=\"/moderation\""));
    }

    [Theory]
    [InlineData("ReportUpheld", "Ladder", "We acted on your report about Ladder")]
    [InlineData("ReportDismissed", "", "We looked into your report about Bobby")]
    [InlineData("OwnListingTakenDown", "Ladder", "We removed your listing: Ladder")]
    [InlineData("WarningReceived", "", "You received a formal warning")]
    public async Task Should_LinkAnAlertAboutAReportToWhatWasDecided(string kind, string title, string text)
    {
        using var api = new StubApi(HttpStatusCode.OK, "[]")
        {
            Others =
            {
                ["/api/v1/me"] = """{"roles":[]}""",
                ["/api/v1/alerts"] = $$"""{"urgent":[],"alerts":[{"id":"{{CaseId}}","kind":"{{kind}}","subjectId":"{{CaseId}}","title":"{{title}}","actorName":"Bobby","createdAtUtc":"2026-07-01T10:00:00+00:00","isSeen":true}],"hasMore":false}""",
                ["/api/v1/alerts/unseen"] = """{"count":0}"""
            }
        };
        (_, string html) = await GetAsync(api, "/Activity", Alice);

        Assert.Matches($"href=\"/reports/{CaseId}\"[^>]*>{text}</a>", html);
    }

    [Fact]
    public async Task Should_OfferToReportOnlyWhatIsNotYourOwn()
    {
        const string link = "href=\"/reports/new?type=Listing&amp;about=11111111-1111-1111-1111-111111111111\"";
        using var own = new StubApi(HttpStatusCode.OK, Listing);
        using var other = new StubApi(HttpStatusCode.OK, Listing.Replace("\"isYours\":true", "\"isYours\":false"));

        Assert.DoesNotContain(link, (await GetAsync(own, ListingPath, Alice)).Html);
        Assert.Contains(link, (await GetAsync(other, ListingPath, Alice)).Html);
        Assert.DoesNotContain(link, (await GetAsync(other, ListingPath, user: null)).Html);
    }

    [Theory]
    [InlineData("type=Conversation", HttpStatusCode.OK)]
    [InlineData("type=Listing", HttpStatusCode.OK)]
    [InlineData("type=Weather", HttpStatusCode.NotFound)]
    public async Task Should_ShowTheReportForm(string type, HttpStatusCode expected)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        (HttpStatusCode status, string html) = await GetAsync(api, $"/reports/new?about={CaseId}&{type}", Alice);

        Assert.Equal(expected, status);
        Assert.Equal(expected == HttpStatusCode.OK, html.Contains(">Send report</button>"));
        Assert.Equal(type.EndsWith("Conversation"), html.Contains("The moderator can then read this conversation."));
    }

    [Theory]
    [InlineData("Waiting", false, "We received your report.")]
    [InlineData("Dismissed", false, "found no reason to act")]
    [InlineData("ListingRemoved", false, "removed the listing")]
    [InlineData("ListingRemoved", true, "We removed your listing: Ladder")]
    [InlineData("Warned", true, "You received a formal warning")]
    public async Task Should_ShowHowAReportStands(string progress, bool isAboutYou, string text)
    {
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"subjectType":"Listing","title":"Ladder","memberName":null,"isAboutYou":{{Json(isAboutYou)}},"reports":[],"progress":"{{progress}}","note":{{(isAboutYou ? "\"Unsafe <b>\"" : "null")}},"closedAtUtc":null}""");
        (_, string html) = await GetAsync(api, $"/reports/{CaseId}", Alice);

        Assert.Contains(text, html);
        Assert.Equal(isAboutYou, html.Contains("Unsafe &lt;b&gt;"));
    }

    [Theory]
    [InlineData("/moderation")]
    [InlineData("/moderation/" + CaseId)]
    [InlineData("/reports/" + CaseId)]
    public async Task Should_RefuseReports_When_TheApiDoes(string path)
    {
        using var api = new StubApi(HttpStatusCode.Forbidden, "");
        (HttpStatusCode status, _) = await GetAsync(api, path, Alice);

        Assert.Equal(HttpStatusCode.Redirect, status);
    }

    [Fact]
    public async Task Should_ShowModeratorsWhatIsReported()
    {
        using var api = new StubApi(HttpStatusCode.OK, $$"""{"cases":[{{Case}}],"hasMore":true}""");
        (_, string html) = await GetAsync(api, "/moderation", Alice);

        Assert.Contains("Listing by Ally: Ladder &lt;b&gt;</a>", html);
        Assert.Contains(">High</strong>", html);
        Assert.Contains("Unsafe: Bobby, a former member", html);
        Assert.Matches("Waiting for [0-9]+ days", html);
        Assert.Contains("href=\"/moderation?pageNumber=2\"", html);
    }

    [Theory]
    [InlineData("Listing", null)]
    [InlineData("Conversation", null)]
    [InlineData("Listing", "ListingRemoved")]
    public async Task Should_ShowModeratorsOneCase(string type, string? outcome)
    {
        string reported = Case.Replace("\"subjectType\":\"Listing\"", $"\"subjectType\":\"{type}\"");
        if (outcome is not null)
            reported = reported.Replace("\"outcome\":null", $"\"outcome\":\"{outcome}\"");
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"case":{{reported}},"description":"Six metres","note":null,"earlierCases":2,"events":[{"kind":"Ranked","detail":"High","accountId":"mod","atUtc":"2020-07-01T10:00:00+00:00"}]}""");
        (_, string html) = await GetAsync(api, $"/moderation/{CaseId}", Alice);

        Assert.Contains("It wobbles &lt;i&gt;", html);
        Assert.Contains("2 reports about Ally have led to action.", html);
        Assert.Contains("Severity set to high", html);
        Assert.Equal(outcome is null, html.Contains(">Close the case</button>"));
        Assert.Equal(outcome is null && type == "Listing", html.Contains("Remove the listing for good"));
        Assert.Equal(type == "Conversation", html.Contains(">Read the conversation</button>"));
        Assert.Equal(outcome is null && type == "Listing", html.Contains("See the listing now"));
        Assert.DoesNotContain(api.Requests, request => request.Contains("/conversation"));
    }

    private const string SuspensionAddress = "/api/v1/members/me/suspension";

    private const string Suspended =
        """{"current":{"reason":"You sold <b> a drill","startedAtUtc":"2026-07-01T23:30:00+00:00","contactEmail":"help@example.com"}}""";

    [Theory]
    [InlineData("/", "Mark it")]
    [InlineData("/Activity", "Mark it")]
    [InlineData("/Suspension", "Your account isn't")]
    public async Task Should_TellASuspendedMemberOnEveryPage(string path, string otherwise)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                [SuspensionAddress] = Suspended,
                ["/api/v1/me"] = """{"roles":[]}""",
                ["/api/v1/requests"] = """[{"id":"33333333-3333-3333-3333-333333333333","listingTitle":"Ladder","status":"Accepted","exchangeStatus":"OnLoan","isYours":true,"memberName":"Ally"}]""",
                ["/api/v1/alerts"] = """{"urgent":[],"alerts":[],"hasMore":false}""",
                ["/api/v1/alerts/unseen"] = """{"count":0}"""
            }
        };
        (HttpStatusCode status, string html) = await GetAsync(api, path, Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Your account is suspended.", html);
        Assert.Contains("You still have to return this:", html);
        Assert.DoesNotContain(otherwise, WebUtility.HtmlDecode(html));
        Assert.DoesNotContain(">Lend an item</a>", html);
        Assert.Equal(path == "/Suspension", html.Contains("You sold &lt;b&gt; a drill"));
        Assert.Equal(path == "/Suspension", html.Contains("mailto:help@example.com"));
        Assert.DoesNotContain("Your account is suspended", (await GetAsync(api, path == "/" ? "/" : "/listings", user: null)).Html);
    }

    [Theory]
    [InlineData("/listings/new")]
    [InlineData("/listings/11111111-1111-1111-1111-111111111111/edit")]
    [InlineData("/requests/new?listing=11111111-1111-1111-1111-111111111111")]
    [InlineData("/members/location")]
    [InlineData("/members/verify")]
    public async Task Should_ExplainInPlaceOfAFormThatIsClosedToThem(string path)
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing) { Others = { [SuspensionAddress] = Suspended } };

        Assert.Equal(HttpStatusCode.Redirect, (await GetAsync(api, path, Alice)).Status);
        Assert.DoesNotContain(api.Requests, request => !request.EndsWith(SuspensionAddress));
    }

    [Fact]
    public async Task Should_LetASuspendedMemberOnlyDeleteAListing()
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing)
        {
            Others = { [SuspensionAddress] = Suspended, ["/api/v1/requests"] = "[]" }
        };
        (_, string html) = await GetAsync(api, ListingPath, Alice);

        Assert.Contains("Nobody else can see it while your account is suspended.", html);
        Assert.Contains("Delete for good", html);
        Assert.DoesNotContain(">Edit</a>", html);
        Assert.DoesNotContain("Mark unavailable", html);
    }

    [Fact]
    public async Task Should_NameAMemberWhoIsNoLongerAvailableWithoutTheirProfile()
    {
        string closed = Request.Replace("\"status\":\"Open\"", "\"status\":\"MemberUnavailable\"")
            .Replace("\"memberId\":\"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77\"", "\"memberId\":null")
            .Replace("\"isYours\":false", "\"isYours\":true");
        using var api = new StubApi(HttpStatusCode.OK, closed) { Others = { ["/api/v1/requests"] = "[]" } };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains("Closed, because one of you was no longer available.", html);
        Assert.Contains("Ally", html);
        Assert.DoesNotContain("/members/0b7f3c52", html);
        Assert.DoesNotContain("href=\"" + ListingPath, html);
        Assert.DoesNotContain("suspended", html);
    }

    [Theory]
    [InlineData(false, false, ">Suspend Ally</button>")]
    [InlineData(true, false, ">Reinstate Ally</button>")]
    [InlineData(true, true, "Only another administrator can")]
    public async Task Should_LetAdministratorsSuspendOrReinstate(bool isSuspended, bool isYou, string expected)
    {
        string ended = isSuspended ? "null" : "\"2026-07-02T10:00:00+00:00\"";
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"memberName":"Ally","isYou":{{Json(isYou)}},"suspensions":[{"id":"{{CaseId}}","reason":"Sold <b>","privateNote":"Third time","caseId":null,"startedBy":"root","startedAtUtc":"2026-07-01T10:00:00+00:00","endedBy":"root","endedAtUtc":{{ended}}}]}""");
        (_, string html) = await GetAsync(api, "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension", Alice);

        Assert.Contains(expected, html);
        Assert.Equal(!isYou, html.Contains("<button type=\"submit\" class=\"btn btn-primary\">"));
        Assert.Contains("Sold &lt;b&gt;", html);
        Assert.Contains("Third time", html);
    }

    [Theory]
    [InlineData("/suspensions")]
    [InlineData("/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension")]
    public async Task Should_RefuseSuspensions_When_TheApiDoes(string path)
    {
        using var api = new StubApi(HttpStatusCode.Forbidden, "");

        Assert.Equal(HttpStatusCode.Redirect, (await GetAsync(api, path, Alice)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(api, path, user: null)).Status);
    }

    [Theory]
    [InlineData("SysAdmin", "null", true)]
    [InlineData("Moderator", "null", false)]
    [InlineData("SysAdmin", "\"NotSuspended\"", false)]
    public async Task Should_OfferADecisionOnlyToAdministratorsOnce(string role, string review, bool isOffered)
    {
        string reported = Case.Replace("\"outcome\":null,\"closedAtUtc\":null", "\"outcome\":\"Escalated\",\"closedAtUtc\":\"2020-07-03T10:00:00+00:00\"");
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"case":{{reported}},"description":"Six metres","note":"Look","review":{{review}},"reviewNote":{{(review == "null" ? "null" : "\"Not so bad\"")}},"earlierCases":0,"events":[]}""")
        {
            Others =
            {
                ["/api/v1/me"] = $$"""{"sub":"alice","roles":["{{role}}"]}""",
                ["/api/v1/moderation/escalations"] = $$"""{"cases":[{{reported}}],"hasMore":true}""",
                ["/api/v1/suspensions"] = $$"""{"running":[{"memberId":"{{CaseId}}","memberName":"Caz","startedAtUtc":"2020-07-03T10:00:00+00:00"}],"hasMore":false}"""
            }
        };
        (_, string html) = await GetAsync(api, $"/moderation/{CaseId}", Alice);
        (_, string queue) = await GetAsync(api, "/suspensions", Alice);

        Assert.Equal(isOffered, html.Contains(">Close without suspending</button>"));
        Assert.Equal(review != "null", html.Contains("Not so bad"));
        Assert.Contains($"href=\"/members/{CaseId}/suspension\"", queue);
        Assert.Contains("Ladder &lt;b&gt;", queue);
        Assert.Contains("pageNumber=2", queue);
    }

    [Fact]
    public async Task Should_ShowWhatIsLeftOfAnExchangeWithSomeoneWhoLeft()
    {
        string request = Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"")
            .Replace("\"memberId\":\"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77\"", "\"memberId\":null")
            .Replace("\"memberName\":\"Ally\"", "\"memberName\":null");
        string exchange = Exchange.Replace("Arranging", "Completed").Replace("\"agreed\":null", "\"agreed\":" + Terms)
            .Replace("\"text\":\"At ten? <i>\"", "\"text\":\"\",\"isDeleted\":true");
        using var api = new StubApi(HttpStatusCode.OK, request) { Others = { [ExchangeAddress] = exchange } };
        (_, string html) = await GetAsync(api, RequestPath, Alice);

        Assert.Contains("<em>Message deleted</em>", html);
        Assert.Contains("<p>A former member</p>", html);
        Assert.Contains("Eggs", html);
        Assert.DoesNotContain("/members/", html);
        Assert.DoesNotContain("Ally", html);
        Assert.DoesNotContain("Publish review", html);
    }

    [Theory]
    [InlineData(1, "", false, ">Delete my account for good</button>")]
    [InlineData(6, "", false, ">Sign in again</button>")]
    [InlineData(null, "", false, ">Sign in again</button>")]
    [InlineData(1, "\"Moderator\"", false, "Ask another administrator")]
    [InlineData(1, "", true, "Finish these first")]
    public async Task Should_OfferToDeleteTheAccountOnlyWhenNothingIsInTheWay(int? minutes, string role, bool isUnfinished, string expected)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}")
        {
            Others =
            {
                ["/api/v1/me"] = $$"""{"roles":[{{role}}]}""",
                ["/api/v1/requests"] =
                    """[{"id":"33333333-3333-3333-3333-333333333333","listingTitle":"Saw","status":"Open","isYours":true,"memberName":"Bobby"}""" +
                    (isUnfinished
                        ? """,{"id":"44444444-4444-4444-4444-444444444444","listingTitle":"Ladder","status":"Accepted","exchangeStatus":"Agreed","isYours":true,"memberName":"Bobby"}]"""
                        : "]")
            }
        };
        string signedInAt = minutes is { } ago ? "|" + DateTimeOffset.UtcNow.AddMinutes(-ago).ToUnixTimeSeconds() : "";
        (HttpStatusCode status, string html) = await GetAsync(api, "/Account/Delete", Alice + signedInAt);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("href=\"/Account/Download\">download your data</a>", html);
        string[] choices = [">Delete my account for good</button>", ">Sign in again</button>", "Ask another administrator", "Finish these first"];
        Assert.Equal([expected], choices.Where(html.Contains));
        Assert.Equal(isUnfinished, html.Contains("href=\"/requests/44444444-4444-4444-4444-444444444444\">Ladder</a>"));
        Assert.DoesNotContain("Saw", html);
        Assert.DoesNotContain(api.Requests, request => request.StartsWith("DELETE"));
    }

    [Theory]
    [InlineData(1, ">Download my data</button>")]
    [InlineData(6, ">Sign in again</button>")]
    [InlineData(null, ">Sign in again</button>")]
    public async Task Should_OfferToDownloadTheirDataOnlyAfterAFreshSignIn(int? minutes, string expected)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        string signedInAt = minutes is { } ago ? "|" + DateTimeOffset.UtcNow.AddMinutes(-ago).ToUnixTimeSeconds() : "";
        (HttpStatusCode status, string html) = await GetAsync(api, "/Account/Download", Alice + signedInAt);

        Assert.Equal(HttpStatusCode.OK, status);
        string[] choices = [">Download my data</button>", ">Sign in again</button>"];
        Assert.Equal([expected], choices.Where(html.Contains));
        Assert.DoesNotContain(api.Requests, request => request.Contains("/export"));
    }

    [Fact]
    public async Task Should_PassOnTheCopyOfTheirData_WithItsName()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}")
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath != ExportAddress)
                    return null;
                var content = new ByteArrayContent("PK-the-zip"u8.ToArray());
                content.Headers.ContentType = new("application/zip");
                content.Headers.ContentDisposition = new("attachment") { FileName = "coop-market-data-2026-07-01.zip" };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, $"{Alice}|{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
        string page = await client.GetStringAsync("/Account/Download");
        string token = System.Text.RegularExpressions.Regex.Match(page, "__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

        using HttpResponseMessage response = await client.PostAsync(
            "/Account/Download", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("PK-the-zip", await response.Content.ReadAsStringAsync());
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("coop-market-data-2026-07-01.zip", response.Content.Headers.ContentDisposition?.FileName);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("POST " + ExportAddress, api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "you signed in more than 5 minutes ago", false)]
    [InlineData(HttpStatusCode.Conflict, "Another download is still running", true)]
    [InlineData(HttpStatusCode.InternalServerError, "role=\"alert\"", true)]
    [InlineData(null, "role=\"alert\"", true)]
    public async Task Should_ExplainWhyNothingWasDownloaded(HttpStatusCode? answer, string expected, bool canRetry)
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}") { Statuses = { [ExportAddress] = answer } };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api, "/Account/Download", "/Account/Download", [], $"{Alice}|{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(expected, html);
        Assert.Equal(canRetry, html.Contains(">Download my data</button>"));
        Assert.Equal(!canRetry, html.Contains(">Sign in again</button>"));
    }

    [Fact]
    public async Task Should_TellTheMemberThatTheirDataWasDownloaded()
    {
        using var api = new StubApi(HttpStatusCode.OK, "[]")
        {
            Others =
            {
                ["/api/v1/alerts"] =
                    """{"urgent":[],"alerts":[{"id":"44444444-4444-4444-4444-444444444440","kind":"DataDownloaded","subjectId":"33333333-3333-3333-3333-333333333333","title":"","actorName":null,"createdAtUtc":"2026-07-01T10:00:00+00:00","isSeen":false}],"hasMore":false}""",
                ["/api/v1/me"] = """{"roles":[]}"""
            }
        };
        (_, string html) = await GetAsync(api, "/activity", Alice);

        Assert.Matches("<a class=\"new\" href=\"/Account/Download[^\"]*\">You downloaded a copy of your data", html);
    }

    [Fact]
    public async Task Should_NotOfferToDeleteTheAccount_When_TheApiFails()
    {
        using var api = new StubApi(HttpStatusCode.ServiceUnavailable, "");
        (_, string html) = await GetAsync(api, "/Account/Delete", $"{Alice}|{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

        Assert.Contains("role=\"alert\"", html);
        Assert.DoesNotContain("Delete my account for good", html);
    }

    [Theory]
    [InlineData(0, "None", null)]
    [InlineData(0, "Possible", ">Vouch for Ally</button>")]
    [InlineData(1, "Given", ">Withdraw your vouch</button>")]
    [InlineData(3, "NeedsVerification", "href=\"/members/verify\">Get verified</a>")]
    public async Task Should_ShowWhoVouches_And_OfferWhatTheViewerCanDo(int count, string yours, string? offer)
    {
        using var api = new StubApi(HttpStatusCode.OK, ProfileWithVouches(count, yours));
        (_, string html) = await GetAsync(api, ProfilePath, "bob|api||Bobby");

        Assert.Equal(offer is not null, html.Contains("<h2>Vouches</h2>"));
        if (offer is not null)
            Assert.Contains(offer, html, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(count > 0, html.Contains(">Bobby &lt;b&gt;</a>, since 12 July 2026"));
        Assert.Equal(count == 3, html.Contains("And 2 more."));
        Assert.Equal(count == 0, html.Contains("No reviews or vouches yet."));
        Assert.Equal(count == 1, html.Contains("No reviews yet. 1 member vouches for them."));
        Assert.Equal(count == 3, html.Contains("No reviews yet. 3 members vouch for them."));
    }

    [Theory]
    [InlineData("Vouch", HttpStatusCode.NoContent, HttpStatusCode.Redirect, null)]
    [InlineData("WithdrawVouch", HttpStatusCode.NoContent, HttpStatusCode.Redirect, null)]
    [InlineData("Vouch", HttpStatusCode.Forbidden, HttpStatusCode.Redirect, null)]
    [InlineData("Vouch", HttpStatusCode.Conflict, HttpStatusCode.OK, "until an administrator has verified your identity or address")]
    [InlineData("Vouch", HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK, "role=\"alert\"")]
    public async Task Should_VouchOrWithdraw_And_ExplainARefusal(
        string handler, HttpStatusCode answer, HttpStatusCode expected, string? message)
    {
        using var api = new StubApi(HttpStatusCode.OK, ProfileWithVouches(1, handler == "Vouch" ? "Possible" : "Given"))
        {
            Statuses = { [$"/api/v1{ProfilePath}/vouch"] = answer }
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api, ProfilePath, $"{ProfilePath}?handler={handler}", [], "bob|api||Bobby");

        Assert.Equal(expected, status);
        Assert.Contains($"{(handler == "Vouch" ? "PUT" : "DELETE")} /api/v1{ProfilePath}/vouch", api.Requests);
        if (message is not null)
            Assert.Contains(message, html);
    }

    private static string ProfileWithVouches(int count, string yours)
    {
        const string vouch = """{"authorId":"44444444-4444-4444-4444-444444444444","authorName":"Bobby <b>","createdAtUtc":"2026-07-12T10:00:00+00:00"}""";
        return Profile.TrimEnd('}') + $$""","vouches":{"count":{{count}},"shown":[{{(count == 0 ? "" : vouch)}}],"yours":"{{yours}}"} }""";
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Should_OfferToBlockOrUnblockAnotherMember(bool isYou, bool isBlocked)
    {
        using var api = new StubApi(
            HttpStatusCode.OK, Profile.Replace("}", $",\"isYou\":{Json(isYou)},\"isBlockedByYou\":{Json(isBlocked)}}}"));
        (_, string html) = await GetAsync(api, ProfilePath, "bob|api||Bobby");

        Assert.Equal(!isYou && !isBlocked, html.Contains(">Block Ally</button>"));
        Assert.Equal(isBlocked, html.Contains(">Unblock Ally</button>"));
        Assert.Equal(isYou, html.Contains("href=\"/members/blocked\">Members you blocked</a>"));
    }

    [Theory]
    [InlineData("Block", "PUT")]
    [InlineData("Unblock", "DELETE")]
    public async Task Should_BlockOrUnblockFromAProfile(string handler, string method)
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile.Replace("}", $",\"isBlockedByYou\":{Json(handler == "Unblock")}}}"))
        {
            Statuses = { [$"/api/v1{ProfilePath}/block"] = HttpStatusCode.NoContent }
        };
        (HttpStatusCode status, _) = await PostFormAsync(api, ProfilePath, $"{ProfilePath}?handler={handler}", [], "bob|api||Bobby");

        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains($"{method} /api/v1{ProfilePath}/block", api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)]
    public async Task Should_ListBlockedMembers_And_UnblockThem(HttpStatusCode answer, HttpStatusCode expected)
    {
        using var api = new StubApi(
            HttpStatusCode.OK,
            """[{"memberId":"44444444-4444-4444-4444-444444444444","memberName":"Bobby <b>","createdAtUtc":"2026-07-12T10:00:00+00:00"}]""")
        {
            Statuses = { ["/api/v1/members/44444444-4444-4444-4444-444444444444/block"] = answer }
        };
        (_, string html) = await GetAsync(api, "/members/blocked", Alice);
        Assert.Contains(">Bobby &lt;b&gt;</a>", html);
        Assert.Contains("Since 12 July 2026", html);

        (HttpStatusCode status, string after) = await PostFormAsync(
            api, "/members/blocked", "/members/blocked?handler=Unblock",
            new() { ["memberId"] = "44444444-4444-4444-4444-444444444444" }, Alice);

        Assert.Equal(expected, status);
        Assert.Contains("DELETE /api/v1/members/44444444-4444-4444-4444-444444444444/block", api.Requests);
        Assert.Equal(expected == HttpStatusCode.OK, after.Contains("role=\"alert\""));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "[]", "You haven't blocked anyone.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", "role=\"alert\"")]
    public async Task Should_ExplainAnEmptyOrMissingListOfBlockedMembers(HttpStatusCode answer, string blocks, string expected)
    {
        using var api = new StubApi(answer, blocks);
        (_, string html) = await GetAsync(api, "/members/blocked", Alice);
        Assert.Contains(expected, html);
    }

    [Fact]
    public async Task Should_LinkToDeletingTheAccountOnlyFromTheOwnProfile()
    {
        foreach (bool isYou in new[] { true, false })
        {
            using var api = new StubApi(HttpStatusCode.OK, Profile.Replace("}", $",\"isYou\":{Json(isYou)}}}"));
            (_, string html) = await GetAsync(api, ProfilePath, Alice);
            Assert.Equal(isYou, html.Contains("href=\"/Account/Delete\">Pause or delete my account</a>"));
            Assert.Equal(isYou, html.Contains("href=\"/Account/Download\">Download my data</a>"));
        }
    }

    [Fact]
    public async Task Should_KeepTheRecordOfAMemberWhoLeftWithoutOfferingAnything()
    {
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"memberName":null,"isYou":false,"suspensions":[{"id":"{{CaseId}}","reason":"Sold it","privateNote":null,"caseId":null,"startedBy":"root","startedAtUtc":"2026-07-01T10:00:00+00:00","endedBy":null,"endedAtUtc":"2026-07-02T10:00:00+00:00"}]}""");
        (_, string html) = await GetAsync(api, "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension", Alice);

        Assert.Contains("<h1>Former member</h1>", html);
        Assert.Contains("when they deleted their account", html);
        Assert.DoesNotContain("class=\"btn btn-primary\">Suspend", html);
        Assert.DoesNotContain("See their profile", html);
    }

    [Fact]
    public async Task Should_SayThatDeletingHasStarted_When_SignedOut()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        (HttpStatusCode status, string html) = await GetAsync(api, "/Account/Deleted", user: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<h1>We are deleting your account</h1>", html);
    }

    [Fact]
    public async Task Should_SayThatAccountIsPaused_When_SignedOut()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        (HttpStatusCode status, string html) = await GetAsync(api, "/Account/Paused", user: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<h1>Your account is paused</h1>", html);
        Assert.Contains("90 days", html);
        Assert.Contains("Reopen", html);
    }

    [Fact]
    public async Task Should_RedirectPausedMemberToReopenPage_AndAllowReopening()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                [SuspensionAddress] = """{"current":null,"paused":{"startedAtUtc":"2026-12-26T10:00:00+00:00","deleteAtUtc":"2027-03-26T10:00:00+00:00"}}"""
            }
        };
        (HttpStatusCode homeStatus, _) = await GetAsync(api, "/", Alice);
        Assert.Equal(HttpStatusCode.Redirect, homeStatus);

        (HttpStatusCode reopenStatus, string reopenHtml) = await GetAsync(api, "/Account/Reopen", Alice);
        Assert.Equal(HttpStatusCode.OK, reopenStatus);
        Assert.Contains("<h1>Your account is paused</h1>", reopenHtml);
        Assert.Contains("26 March 2027", reopenHtml);
        Assert.Contains(">Reopen</button>", reopenHtml);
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
    public async Task Should_EmitValidationAriaAndAlert_When_ListingsSearchValidationFails()
    {
        using var api = new StubApi(HttpStatusCode.OK, "[]")
        {
            Respond = request => request.RequestUri?.AbsolutePath == "/api/v1/listings/nearby"
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Place":["Choose a town or village from the list."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await GetAsync(api, "/listings?place=Nowhere", user: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<div class=\"alert alert-error\" role=\"alert\">", html);
        string placeTag = FindControlTag(html, "place");
        Assert.Contains("aria-invalid=\"true\"", placeTag);
        Assert.Contains("input-validation-error", placeTag);
        Assert.Contains("aria-describedby=\"place-hint place-error\"", placeTag);

        string radiusTag = FindControlTag(html, "radius");
        Assert.DoesNotContain("aria-invalid", radiusTag);
        Assert.DoesNotContain("input-validation-error", radiusTag);
    }

    [Fact]
    public async Task Should_EmitValidationAriaAndPhotoWarningAlert_When_NewListingValidationFails()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/listings/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Title":["Give it a title."],"Place":["Choose a town or village."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            "/listings/new",
            "/listings/new",
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["kind"] = "Item",
                ["title"] = "",
                ["description"] = "Six metres",
                ["place"] = "Nowhere"
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(
            "<div class=\"alert alert-error\" role=\"alert\">Your listing isn&#x27;t published yet. Correct the fields below, and choose your photos again.</div>",
            html);

        string titleTag = FindControlTag(html, "title");
        Assert.Contains("aria-invalid=\"true\"", titleTag);
        Assert.Contains("input-validation-error", titleTag);
        Assert.Contains("aria-describedby=\"title-hint title-error\"", titleTag);

        string placeTag = FindControlTag(html, "place");
        Assert.Contains("aria-invalid=\"true\"", placeTag);
        Assert.Contains("input-validation-error", placeTag);

        string descriptionTag = FindControlTag(html, "description");
        Assert.DoesNotContain("aria-invalid", descriptionTag);
        Assert.DoesNotContain("input-validation-error", descriptionTag);
    }

    [Fact]
    public async Task Should_EmitValidationAriaAndPhotoWarningAlert_When_EditListingValidationFails()
    {
        using var api = new StubApi(HttpStatusCode.OK, Listing)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Description":["Describe what you are lending."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            ListingPath + "/edit",
            ListingPath + "/edit",
            new Dictionary<string, string>
            {
                ["title"] = "Ladder",
                ["description"] = "",
                ["place"] = "Cork"
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(
            "<div class=\"alert alert-error\" role=\"alert\">Your changes aren&#x27;t saved yet. Correct the fields below, and choose any new photos again.</div>",
            html);

        string descriptionTag = FindControlTag(html, "description");
        Assert.Contains("aria-invalid=\"true\"", descriptionTag);
        Assert.Contains("input-validation-error", descriptionTag);
        Assert.Contains("aria-describedby=\"description-hint description-error\"", descriptionTag);

        string titleTag = FindControlTag(html, "title");
        Assert.DoesNotContain("aria-invalid", titleTag);
        Assert.DoesNotContain("input-validation-error", titleTag);
    }

    [Fact]
    public async Task Should_EmitValidationAriaAndAlert_When_MemberLocationValidationFails()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.RequestUri?.AbsolutePath == "/api/v1/members/me/area"
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Place":["Choose a town or village from the list."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            "/Members/Location",
            "/Members/Location",
            new Dictionary<string, string> { ["place"] = "Nowhere" },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<div class=\"alert alert-error\" role=\"alert\">", html);
        string placeTag = FindControlTag(html, "place");
        Assert.Contains("aria-invalid=\"true\"", placeTag);
        Assert.Contains("input-validation-error", placeTag);
        Assert.Contains("aria-describedby=\"place-hint place-error\"", placeTag);
    }

    [Fact]
    public async Task Should_EmitValidationAriaAndAlert_When_NewRequestValidationFails()
    {
        string otherListing = Listing.Replace("\"isYours\":true", "\"isYours\":false");
        using var api = new StubApi(HttpStatusCode.OK, otherListing)
        {
            Others =
            {
                ["/api/v1/members/me"] = Profile,
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/requests/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Purpose":["Say what you need it for."],"DaysOpen":["Choose a valid wait."]}}""")
                : null
        };
        const string path = "/requests/new?listing=11111111-1111-1111-1111-111111111111";
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path,
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["listing"] = "11111111-1111-1111-1111-111111111111",
                ["purpose"] = "",
                ["timing"] = "Saturday",
                ["daysOpen"] = "99"
            },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<div class=\"alert alert-error\" role=\"alert\">", html);

        string purposeTag = FindControlTag(html, "purpose");
        Assert.Contains("aria-invalid=\"true\"", purposeTag);
        Assert.Contains("input-validation-error", purposeTag);
        Assert.Contains("aria-describedby=\"purpose-hint purpose-error\"", purposeTag);

        string daysOpenTag = FindControlTag(html, "daysOpen");
        Assert.Contains("aria-invalid=\"true\"", daysOpenTag);
        Assert.Contains("input-validation-error", daysOpenTag);

        string timingTag = FindControlTag(html, "timing");
        Assert.DoesNotContain("aria-invalid", timingTag);
        Assert.DoesNotContain("input-validation-error", timingTag);
    }

    [Theory]
    [InlineData("Propose", "InReturn", "inReturn", "text")]
    [InlineData("Message", "Text", "text", "inReturn")]
    [InlineData("Close", "Reason", "reason", "text")]
    public async Task Should_EmitValidationAriaAndTopAlert_When_ExchangeFormValidationFails(
        string handler, string errorKey, string invalidControlId, string validControlId)
    {
        string acceptedRequest = Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"");
        using var api = new StubApi(HttpStatusCode.OK, acceptedRequest)
        {
            Others =
            {
                [ExchangeAddress] = Exchange,
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method != HttpMethod.Get &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/exchanges/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, $$$"""{"errors":{"{{{errorKey}}}":["Enter a valid value."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            RequestPath,
            $"{RequestPath}?handler={handler}",
            new Dictionary<string, string>
            {
                ["messageId"] = Guid.NewGuid().ToString(),
                [invalidControlId] = ""
            },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<div class=\"alert alert-error\" role=\"alert\">", html);

        string invalidTag = FindControlTag(html, invalidControlId);
        Assert.Contains("aria-invalid=\"true\"", invalidTag);
        Assert.Contains("input-validation-error", invalidTag);

        string validTag = FindControlTag(html, validControlId);
        Assert.DoesNotContain("aria-invalid", validTag);
        Assert.DoesNotContain("input-validation-error", validTag);
    }

    [Theory]
    [InlineData("/listings/new")]
    [InlineData(ListingPath + "/edit")]
    [InlineData("/listings")]
    [InlineData("/Members/Location")]
    [InlineData("/requests/new?listing=11111111-1111-1111-1111-111111111111")]
    [InlineData(RequestPath)]
    public async Task Should_OmitValidationAlertAndAriaInvalid_When_StorefrontFormIsValid(string path)
    {
        string body = path.StartsWith("/requests/new", StringComparison.Ordinal)
            ? Listing.Replace("\"isYours\":true", "\"isYours\":false")
            : path == RequestPath
                ? Request.Replace("\"status\":\"Open\"", "\"status\":\"Accepted\"")
                : path.EndsWith("/edit", StringComparison.Ordinal)
                    ? Listing
                    : Profile;
        using var api = new StubApi(HttpStatusCode.OK, body)
        {
            Others =
            {
                [ExchangeAddress] = Exchange,
                ["/api/v1/places"] = """["Cork"]""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            }
        };
        (HttpStatusCode status, string html) = await GetAsync(api, path, Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("role=\"alert\"", html);
        Assert.DoesNotContain("aria-invalid=\"true\"", html);
        Assert.DoesNotContain("input-validation-error", html);
    }

    [Fact]
    public async Task Should_RenderAccessibilityPrimitives_When_HomePage()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        string html = await GetHomePageAsync(api, user: null);

        Assert.Contains("<a class=\"skip-link\" href=\"#main-content\">Skip to main content</a>", html);
        Assert.Contains("<main id=\"main-content\" class=\"main-content\" tabindex=\"-1\">", html);
        Assert.Contains("<nav class=\"nav-links\" aria-label=\"Primary\">", html);
        Assert.Matches("<a[^>]*aria-current=\"page\"[^>]*>Home</a>", html);
    }

    [Fact]
    public async Task Should_CachePlacesAcrossPages_When_PlacesAreLoaded()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork, Co. Cork","Dublin, Co. Dublin"]""",
                ["/api/v1/listings/nearby"] = NearbyListings,
                [$"/api/v1{ListingPath}"] = Listing,
                ["/api/v1/alerts/unseen"] = """{"count":0}"""
            }
        };

        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory =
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

        using HttpClient visitor = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        using HttpClient member = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        member.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, Alice);

        foreach ((HttpClient client, string path) in new[]
                 {
                     (visitor, "/listings"),
                     (visitor, "/listings?place=Cork"),
                     (member, "/listings/new"),
                     (member, $"{ListingPath}/edit"),
                     (member, "/Members/Location")
                 })
        {
            using HttpResponseMessage response = await client.GetAsync(path);
            string html = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Cork, Co. Cork", html);
            Assert.Contains("Dublin, Co. Dublin", html);
        }

        Assert.Single(api.Requests, request => request == "GET /api/v1/places");
    }

    [Fact]
    public async Task Should_IdentifyInputPurposeOnMemberLocationOnly_When_RenderingPlaceInputs()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/places"] = """["Cork","Dublin"]""",
                ["/api/v1/alerts/unseen"] = """{"count":0}""",
                [SuspensionAddress] = """{"current":null}"""
            }
        };

        (HttpStatusCode locationStatus, string locationHtml) = await GetAsync(api, "/Members/Location", Alice);
        Assert.Equal(HttpStatusCode.OK, locationStatus);
        var locationPlaceInput = System.Text.RegularExpressions.Regex.Match(locationHtml, "<input\\b[^>]*\\bid=\"place\"[^>]*>");
        Assert.True(locationPlaceInput.Success);
        Assert.Contains("autocomplete=\"address-level2\"", locationPlaceInput.Value);
        Assert.Contains("list=\"places\"", locationPlaceInput.Value);
        Assert.DoesNotContain("autocomplete=\"off\"", locationPlaceInput.Value);
        Assert.Contains("<datalist id=\"places\">", locationHtml);

        (HttpStatusCode listingsStatus, string listingsHtml) = await GetAsync(api, "/listings", user: null);
        Assert.Equal(HttpStatusCode.OK, listingsStatus);
        var searchPlaceInput = System.Text.RegularExpressions.Regex.Match(listingsHtml, "<input\\b[^>]*\\bid=\"place\"[^>]*>");
        Assert.True(searchPlaceInput.Success);
        Assert.Contains("autocomplete=\"off\"", searchPlaceInput.Value);
        Assert.Contains("list=\"places\"", searchPlaceInput.Value);
        Assert.DoesNotContain("autocomplete=\"address-level2\"", searchPlaceInput.Value);
    }

    private const string DefaultValidationAlert =
        "<div class=\"alert alert-error\" role=\"alert\">Correct the fields below and try again.</div>";

    private const string PhotoValidationAlert =
        "<div class=\"alert alert-error\" role=\"alert\">Nothing was sent yet. Correct the fields below, and choose your photos again.</div>";

    private static string ValidationErrorJson(string field, string message) =>
        $$$"""{"errors":{"{{{field}}}":["{{{message}}}"]}}""";

    [Theory]
    [InlineData("Text", "Say what happened.")]
    [InlineData("Photos", "Choose at most 3 photos.")]
    public async Task Should_EmitPhotoWarningAlert_When_ClaimDisputeValidationFails(string field, string message)
    {
        using var api = new StubApi(HttpStatusCode.OK, Claim)
        {
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/claims/88888888-8888-8888-8888-888888888888/statements/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            ClaimPath,
            ClaimPath + "?handler=Dispute",
            new Dictionary<string, string>
            {
                ["statementId"] = Guid.NewGuid().ToString(),
                ["text"] = ""
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhotoValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
        Assert.Contains("<details open=\"open\">", html);
    }

    [Theory]
    [InlineData("Answer", false, "Answer", "Write your answer.")]
    [InlineData("Change", true, "Wanted", "Say what would put it right.")]
    public async Task Should_EmitDefaultValidationAlertWithoutPhotoWarning_When_ClaimAnswerOrChangeValidationFails(
        string handler, bool isYours, string field, string message)
    {
        const string questionId = "77777777-7777-7777-7777-777777777777";
        string question = $$"""{"id":"{{questionId}}","isForYou":true,"text":"Since when?","askedAtUtc":"2026-07-03T10:00:00+00:00","answerByUtc":"2026-07-10T10:00:00+00:00","answer":null}""";
        string claim = Claim
            .Replace("\"isYours\":false,\"memberName\"", $"\"isYours\":{Json(isYours)},\"memberName\"")
            .Replace("\"Waiting\"", $"\"Disputed\",\"questions\":[{question}]");
        using var api = new StubApi(HttpStatusCode.OK, claim)
        {
            Respond = request => request.Method == HttpMethod.Put &&
                (request.RequestUri?.AbsolutePath.Contains("/answers/", StringComparison.Ordinal) == true ||
                 request.RequestUri?.AbsolutePath.EndsWith("/wanted", StringComparison.Ordinal) == true)
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        Dictionary<string, string> fields = handler == "Answer"
            ? new Dictionary<string, string> { ["questionId"] = questionId, ["answer"] = "" }
            : new Dictionary<string, string> { ["wanted"] = "" };

        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            ClaimPath,
            $"{ClaimPath}?handler={handler}",
            fields,
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.DoesNotContain("choose your photos again", html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitDefaultValidationAlert_When_ReportNewValidationFails()
    {
        string getPath = $"/reports/new?type=Listing&about={CaseId}";
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/reports/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Details":["Say what happened."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            getPath,
            "/reports/new",
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["type"] = "Listing",
                ["about"] = CaseId,
                ["reason"] = "Unsafe",
                ["details"] = ""
            },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Theory]
    [InlineData("Close", null, "/closing", "Outcome", "Choose what to do.")]
    [InlineData("Decline", "Escalated", "/review", "Note", "Say why not.")]
    public async Task Should_EmitDefaultValidationAlert_When_ModerationCaseValidationFails(
        string handler, string? outcome, string apiSuffix, string field, string message)
    {
        string reported = outcome is null
            ? Case
            : Case.Replace("\"outcome\":null,\"closedAtUtc\":null", $"\"outcome\":\"{outcome}\",\"closedAtUtc\":\"2020-07-03T10:00:00+00:00\"");
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"case":{{reported}},"description":"Six metres","note":null,"review":null,"reviewNote":null,"earlierCases":0,"events":[]}""")
        {
            Others =
            {
                ["/api/v1/me"] = """{"sub":"alice","roles":["SysAdmin"]}"""
            },
            Respond = request => request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsolutePath.EndsWith(apiSuffix, StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        Dictionary<string, string> fields = handler == "Close"
            ? new Dictionary<string, string> { ["reportCount"] = "2", ["outcome"] = "", ["note"] = "" }
            : new Dictionary<string, string> { ["note"] = "" };

        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            $"/moderation/{CaseId}",
            $"/moderation/{CaseId}?handler={handler}",
            fields,
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Theory]
    [InlineData("Ask", "PUT", "/questions/", "Text", "Write your question.")]
    [InlineData("Decide", "POST", "/decision", "Reason", "Explain your decision.")]
    public async Task Should_EmitDefaultValidationAlert_When_ModerationClaimValidationFails(
        string handler, string method, string apiSegment, string field, string message)
    {
        using var api = new StubApi(HttpStatusCode.OK, ClaimCase)
        {
            Respond = request => request.Method.Method == method &&
                request.RequestUri?.AbsolutePath.Contains(apiSegment, StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, ValidationErrorJson(field, message))
                : null
        };
        Dictionary<string, string> fields = handler == "Ask"
            ? new Dictionary<string, string> { ["questionId"] = Guid.NewGuid().ToString(), ["of"] = "Owner", ["text"] = "" }
            : new Dictionary<string, string> { ["steps"] = "1", ["decision"] = "Nobody", ["reason"] = "" };

        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            "/moderation" + ClaimPath,
            $"/moderation{ClaimPath}?handler={handler}",
            fields,
            "mod|api");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitDefaultValidationAlert_When_MemberSuspensionValidationFails()
    {
        const string path = "/members/0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77/suspension";
        using var api = new StubApi(
            HttpStatusCode.OK,
            """{"memberName":"Ally","isYou":false,"suspensions":[]}""")
        {
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/suspensions/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Reason":["Say why you are suspending them."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path + "?handler=Suspend",
            new Dictionary<string, string>
            {
                ["suspension"] = Guid.NewGuid().ToString(),
                ["reason"] = ""
            },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitDefaultValidationAlert_When_VerificationDecisionValidationFails()
    {
        string path = $"/verifications/{VerificationId}";
        using var api = new StubApi(
            HttpStatusCode.OK,
            $$"""{"id":"{{VerificationId}}","memberId":"{{VerificationId}}","memberName":"Ally","fullName":"Alice","kind":"Identity","place":"Cork, Co. Cork","hasMoved":false,"isNewAddress":false,"sentAtUtc":"2027-03-01T10:00:00+00:00","status":"Pending","decidedAtUtc":null,"reason":null,"pictureIds":["{{VerificationId}}"]}""")
        {
            Respond = request => request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsolutePath == $"/api/v1/verifications/{VerificationId}/decision"
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Reason":["Say what to send instead."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path + "?handler=Reject",
            new Dictionary<string, string> { ["reason"] = "" },
            Alice);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(DefaultValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitPhotoWarningAlertViaSharedPartial_When_NewClaimValidationFails()
    {
        const string loanId = "33333333-3333-3333-3333-333333333333";
        string path = $"/claims/new/{loanId}";
        using var api = new StubApi(HttpStatusCode.OK, Request)
        {
            Others =
            {
                [$"/api/v1/exchanges/{loanId}"] = """{"status":"OnLoan","isOpen":true,"possibleClaims":["Damaged"],"messages":[]}""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith($"/api/v1/exchanges/{loanId}/claims/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Text":["Tell us what happened."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            path,
            path,
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["kind"] = "Damaged",
                ["text"] = "",
                ["wanted"] = "Repair it"
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhotoValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public async Task Should_EmitPhotoWarningAlertViaSharedPartial_When_MemberVerifyValidationFails()
    {
        using var api = new StubApi(HttpStatusCode.OK, Profile)
        {
            Others =
            {
                ["/api/v1/members/me/verifications"] = """{"area":"Cork","summary":null,"latest":null}""",
                ["/api/v1/loans"] = "[]",
                [SuspensionAddress] = """{"current":null}"""
            },
            Respond = request => request.Method == HttpMethod.Put &&
                request.RequestUri?.AbsolutePath.StartsWith("/api/v1/members/me/verifications/", StringComparison.Ordinal) == true
                ? JsonResponse(HttpStatusCode.BadRequest, """{"errors":{"Photos":["Add at least one photo."]}}""")
                : null
        };
        (HttpStatusCode status, string html) = await PostFormAsync(
            api,
            "/members/verify",
            "/members/verify",
            new Dictionary<string, string>
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["kind"] = "Identity"
            },
            Alice,
            multipart: true);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhotoValidationAlert, html);
        Assert.Single(Regex.Matches(html, "role=\"alert\""));
    }

    [Fact]
    public void Should_RenderValidationAlertInEveryRazorPageThatCallsModelStateAddErrors()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CoopMarket.slnx")))
            root = root.Parent;

        Assert.NotNull(root);
        string pagesRoot = Path.Combine(root.FullName, "src", "CoopMarket.Web", "Pages");
        string[] pageModels = Directory.GetFiles(pagesRoot, "*.cshtml.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(pageModels);

        List<string> missing = [];
        int checkedCount = 0;
        foreach (string modelFile in pageModels)
        {
            string code = File.ReadAllText(modelFile);
            if (!code.Contains("ModelState.AddErrors(", StringComparison.Ordinal))
                continue;

            checkedCount++;
            string viewFile = modelFile[..^3];
            Assert.True(File.Exists(viewFile), $"Expected Razor view paired with {modelFile}");
            string view = File.ReadAllText(viewFile);
            bool hasSharedPartial = view.Contains("_ValidationAlert", StringComparison.Ordinal);
            bool hasAlertValidationSummary =
                view.Contains("asp-validation-summary=", StringComparison.Ordinal) &&
                view.Contains("role=\"alert\"", StringComparison.Ordinal);

            if (!hasSharedPartial && !hasAlertValidationSummary)
                missing.Add(Path.GetRelativePath(root.FullName, viewFile));
        }

        Assert.True(checkedCount > 0, "Expected at least one Razor Page model calling ModelState.AddErrors.");
        Assert.Empty(missing);
    }

    private const string Alice = "alice|api||Ally";

    private const string ExportAddress = "/api/v1/members/me/export";

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    private static string FindControlTag(string html, string id)
    {
        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
            html,
            $@"<(?:input|textarea|select)\b[^>]*\bid=""{System.Text.RegularExpressions.Regex.Escape(id)}""[^>]*>");
        Assert.True(match.Success, $"Expected form control with id=\"{id}\" in rendered HTML.");
        return match.Value;
    }

    private static async Task<(HttpStatusCode Status, string Html)> PostFormAsync(
        StubApi api,
        string getPath,
        string postPath,
        Dictionary<string, string> formFields,
        string user,
        bool multipart = false)
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory =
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
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);

        string getHtml = await client.GetStringAsync(getPath);
        System.Text.RegularExpressions.Match tokenMatch = System.Text.RegularExpressions.Regex.Match(
            getHtml,
            @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""");
        Assert.True(tokenMatch.Success, "Expected antiforgery token on GET response.");

        var payload = new Dictionary<string, string>(formFields)
        {
            ["__RequestVerificationToken"] = tokenMatch.Groups[1].Value
        };

        using HttpContent content = multipart
            ? CreateMultipartContent(payload)
            : new FormUrlEncodedContent(payload);
        using HttpResponseMessage response = await client.PostAsync(postPath, content);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static MultipartFormDataContent CreateMultipartContent(Dictionary<string, string> fields)
    {
        var form = new MultipartFormDataContent();
        foreach ((string key, string value) in fields)
            form.Add(new StringContent(value), key);
        return form;
    }

    private static async Task<string> GetHomePageAsync(StubApi api, string? user, bool allowRegistration = true)
    {
        (HttpStatusCode status, string html) = await GetAsync(api, "/", user, allowRegistration);
        Assert.Equal(HttpStatusCode.OK, status);
        return html;
    }

    private static WebApplicationFactory<CoopMarketWebEntryPoint> CreateFactory(
        StubApi api, TimeProvider? clock = null, bool allowRegistration = true) =>
        new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Accounts:AllowRegistration", allowRegistration.ToString());
            builder.WithoutModuleDatabases();
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services =>
            {
                if (clock is not null)
                    services.Replace(ServiceDescriptor.Singleton(clock));

                services
                    .AddHttpClient<CoopMarketApiClient>()
                    .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                    .ConfigurePrimaryHttpMessageHandler(() => api);
            });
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

    /// <param name="api">Answers the website's calls.</param>
    /// <param name="path">The page to open.</param>
    /// <param name="user">See <see cref="TestAuthHandler" />, or null for a visitor.</param>
    /// <param name="allowRegistration">The website's setting.</param>
    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(
        StubApi api, string path, string? user, bool allowRegistration = true, TimeProvider? clock = null)
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api, clock, allowRegistration);
        using HttpClient client = CreateClient(factory, user);

        using HttpResponseMessage response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static WebApplicationFactory<CoopMarketWebEntryPoint> CreateWebFactory(
        HttpMessageHandler handler, bool allowRegistration = true) =>
        new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Accounts:AllowRegistration", allowRegistration.ToString());
            builder.WithoutModuleDatabases();
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services => services
                .AddHttpClient<CoopMarketApiClient>()
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                .ConfigurePrimaryHttpMessageHandler(() => handler));
        });

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    /// <summary>
    ///     Gives every call the same answer, except those in <see cref="Others" />, or fails to connect when there is no
    ///     status.
    /// </summary>
    private sealed class StubApi(HttpStatusCode? status, string json) : HttpMessageHandler
    {
        private readonly Lock _requestsLock = new();

        public List<string> Requests { get; } = [];

        /// <summary>Answers to particular addresses, without their queries.</summary>
        public Dictionary<string, string> Others { get; init; } = new()
        {
            ["/api/v1/loans"] = "[]",
            ["/api/v1/commerce/me"] = """{"roles":[],"defaultRole":null,"needsBusinessProfile":false,"business":null}""",
            [SuspensionAddress] = """{"current":null}"""
        };

        /// <summary>Optional status overrides for particular addresses, without their queries.</summary>
        public Dictionary<string, HttpStatusCode?> Statuses { get; init; } = [];

        /// <summary>Optional custom response per request, falling back to <see cref="Others" /> and <paramref name="status" />.</summary>
        public Func<HttpRequestMessage, HttpResponseMessage?>? Respond { get; init; }

        public Func<HttpRequestMessage, CancellationToken, Task>? OnRequestAsync { get; init; }

        public Func<HttpRequestMessage, string?>? ResponseFor { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : " " + await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_requestsLock)
                Requests.Add($"{request.Method} {request.RequestUri?.PathAndQuery}{body}");
            if (OnRequestAsync is not null)
                await OnRequestAsync(request, cancellationToken);
            if (Respond?.Invoke(request) is { } custom)
                return custom;
            HttpStatusCode? responseStatus = Statuses.TryGetValue(request.RequestUri!.AbsolutePath, out HttpStatusCode? overrideStatus)
                ? overrideStatus
                : status;
            return responseStatus is null
                ? throw new HttpRequestException()
                : new HttpResponseMessage(responseStatus.Value)
                {
                    Content = new StringContent(
                        ResponseFor?.Invoke(request) ?? Others.GetValueOrDefault(request.RequestUri!.AbsolutePath, json),
                        System.Text.Encoding.UTF8, "application/json")
                };
        }
    }
}
