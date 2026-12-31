using System.Net;
using CoopMarket.Web;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CoopMarket.Platform.IntegrationTests;

public sealed partial class CoopMarketWebIntegrationTests
{
    [Fact]
    public async Task Should_ShowChampionBadgeAdminToggleAndDistinguishedVouches()
    {
        const string memberId = "55555555-5555-5555-5555-555555555555";
        const string authorId = "66666666-6666-6666-6666-666666666666";
        const string withdrawnAuthorId = "77777777-7777-7777-7777-777777777777";
        string profileJson = $$"""
            {"id":"{{memberId}}","displayName":"Niamh","joinedAtUtc":"2026-12-01T10:00:00+00:00",
             "area":"Cork","isYou":false,"isCommunityChampion":true,"canManageChampion":true,
             "vouches":{"count":1,"yours":"None","shown":[
                 {"authorId":"{{authorId}}","authorName":"Colm","createdAtUtc":"2026-12-10T10:00:00+00:00","isChampion":true,"isWithdrawn":false},
                 {"authorId":"{{withdrawnAuthorId}}","authorName":"Siobhan","createdAtUtc":"2026-12-05T10:00:00+00:00","isChampion":true,"isWithdrawn":true}
             ] } }
            """;
        using var api = new StubApi(HttpStatusCode.OK, profileJson)
        {
            Others =
            {
                ["/api/v1/listings"] = """{"listings":[],"hasMore":false}""",
                ["/api/v1/projects"] = """{"projects":[],"hasMore":false}""",
                [$"/api/v1/members/{memberId}/reviews"] = """{"summary":null,"reviews":[],"hasMore":false}""",
                [$"/api/v1/members/{memberId}/buyer-ratings"] = """{"summary":null,"ratings":[],"hasMore":false}""",
                ["/api/v1/members/me/area-prompt"] = """{"show":false}"""
            },
            Statuses = { [$"/api/v1/members/{memberId}/champion"] = HttpStatusCode.NoContent }
        };
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory = CreateFactory(api);
        using HttpClient client = CreateClient(factory, "admin|api|SysAdmin|Admin");

        string html = await client.GetStringAsync($"/members/{memberId}");
        Assert.Contains("Community Champion", html);
        Assert.Contains("Community Champion vouch", html);
        Assert.Contains("Community Champion vouch (withdrawn)", html);
        Assert.Contains("Remove Community Champion", html);

        (HttpStatusCode status, _) = await PostFormAsync(
            api, $"/members/{memberId}", $"/members/{memberId}?handler=Champion",
            new() { ["isChampion"] = "false" }, "admin|api|SysAdmin|Admin");
        Assert.Equal(HttpStatusCode.Redirect, status);
        Assert.Contains($"PUT /api/v1/members/{memberId}/champion {{\"isChampion\":false}}", api.Requests);
    }
}
