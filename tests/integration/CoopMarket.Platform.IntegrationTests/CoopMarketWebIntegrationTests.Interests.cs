using System.Net;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CoopMarket.Platform.IntegrationTests;

public sealed partial class CoopMarketWebIntegrationTests
{
    [Fact]
    public async Task Should_LetSeekerRegisterAndWithdrawInterestOnOnLoanItemAndActivityPage()
    {
        string onLoanJson = $$"""
            {"id":"11111111-1111-1111-1111-111111111111","kind":"Item","title":"Extension ladder",
             "description":"Six metres","area":"Cork","isAvailable":false,"isPromised":true,"isOnLoan":true,
             "hasExpired":false,"publishedAtUtc":"2026-12-20T10:00:00+00:00","photoIds":[],
             "memberId":"0b7f3c52-8c11-4f0a-9d43-6a1f0c2e5b77","memberName":"Ally","isYours":false,
             "hasRegisteredInterest":false}
            """;
        using var api = new StubApi(HttpStatusCode.OK, onLoanJson)
        {
            Others =
            {
                ["/api/v1/requests"] = "[]",
                ["/api/v1/loans"] = "[]",
                ["/api/v1/members/me/area-prompt"] = """{"show":false}"""
            },
            Statuses = { [$"/api/v1{ListingPath}/interest"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "carol|api||Carol");

        string details = await client.GetStringAsync(ListingPath);
        Assert.Contains("Register interest", details);

        (HttpStatusCode registerStatus, _) = await PostFormAsync(
            api, ListingPath, ListingPath + "?handler=Interest", new() { ["register"] = "true" }, "carol|api||Carol");
        Assert.Equal(HttpStatusCode.Redirect, registerStatus);
        Assert.Contains($"PUT /api/v1{ListingPath}/interest", api.Requests);

        string watchedJson = onLoanJson.Replace("\"hasRegisteredInterest\":false", "\"hasRegisteredInterest\":true");
        using var watchedApi = new StubApi(HttpStatusCode.OK, watchedJson)
        {
            Others =
            {
                ["/api/v1/requests"] = "[]",
                ["/api/v1/loans"] = "[]",
                ["/api/v1/members/me/area-prompt"] = """{"show":false}""",
                ["/api/v1/alerts"] = """{"urgent":[],"alerts":[],"hasMore":false}""",
                ["/api/v1/me"] = """{"roles":[]}""",
                ["/api/v1/listings/interests"] = """[{"listingId":"11111111-1111-1111-1111-111111111111","title":"Extension ladder","area":"Cork","isOnLoan":true,"isAvailable":false,"createdAtUtc":"2026-12-25T10:00:00+00:00"}]"""
            },
            Statuses = { [$"/api/v1{ListingPath}/interest"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> watchedFactory = CreateFactory(watchedApi);
        using HttpClient watchedClient = CreateClient(watchedFactory, "carol|api||Carol");

        Assert.Contains("Withdraw interest", await watchedClient.GetStringAsync(ListingPath));
        string activity = await watchedClient.GetStringAsync("/Activity");
        Assert.Contains("Items you're watching", activity);
        Assert.Contains("Extension ladder", activity);

        (HttpStatusCode withdrawStatus, _) = await PostFormAsync(
            watchedApi, "/Activity", "/Activity?handler=WithdrawInterest",
            new() { ["listingId"] = "11111111-1111-1111-1111-111111111111" }, "carol|api||Carol");
        Assert.Equal(HttpStatusCode.Redirect, withdrawStatus);
        Assert.Contains($"DELETE /api/v1{ListingPath}/interest", watchedApi.Requests);
    }
}
