using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers registering interest in on-loan items and alerting watchers when the loan closes (US-036).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ListingInterestTests(SqlServerFixture sqlServer) : BorrowedLadderTests(sqlServer)
{
    [Fact]
    public async Task Should_RegisterShowAndAlertOnReturn_And_RespectWithdrawalAndBlocks()
    {
        HttpClient dan = await SignInAsync("dan", "Danny");
        HttpClient eve = await SignInAsync("eve", "Evie");
        Guid aliceId = await MemberIdAsync("alice");
        Guid eveId = await MemberIdAsync("eve");

        // Available (not yet on loan) rejects interest registration.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Carol.PutAsync($"/api/v1/listings/{ListingId}/interest", null)));

        // Hand over the ladder so it is now on loan.
        await HandOverAsync();

        // Owner cannot watch own listing; blocked member gets 409 without disclosing block.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Alice.PutAsync($"/api/v1/listings/{ListingId}/interest", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsync($"/api/v1/members/{eveId}/block", null)));
        using HttpResponseMessage blocked = await eve.PutAsync($"/api/v1/listings/{ListingId}/interest", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.DoesNotContain("block", await blocked.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Carol and Dan register interest (idempotent).
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.PutAsync($"/api/v1/listings/{ListingId}/interest", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.PutAsync($"/api/v1/listings/{ListingId}/interest", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(dan.PutAsync($"/api/v1/listings/{ListingId}/interest", null)));

        Assert.True((await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")).GetProperty("hasRegisteredInterest").GetBoolean());
        JsonElement[] carolInterests = await Carol.GetFromJsonAsync<JsonElement[]>("/api/v1/listings/interests") ?? [];
        Assert.Equal(ListingId, Assert.Single(carolInterests).GetProperty("listingId").GetGuid());

        // Dan withdraws interest before return.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(dan.DeleteAsync($"/api/v1/listings/{ListingId}/interest")));
        Assert.Empty(await dan.GetFromJsonAsync<JsonElement[]>("/api/v1/listings/interests") ?? []);

        // Return closes the loan and releases the listing: Carol is alerted, Dan is not, and interests are cleared.
        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));
        Assert.Contains(await AlertsAsync(Carol), alert => Read(alert) == ("ListingAvailableAgain", ListingId, "Ladder", "Ally"));
        Assert.DoesNotContain(await AlertsAsync(dan), alert => Read(alert).Item1 == "ListingAvailableAgain");
        Assert.Empty(await Carol.GetFromJsonAsync<JsonElement[]>("/api/v1/listings/interests") ?? []);
        Assert.Equal(aliceId, await MemberIdAsync("alice"));
    }

    [Fact]
    public async Task Should_NotAlertWatchers_When_LoanClosedWithoutReturn()
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.PutAsync($"/api/v1/listings/{ListingId}/interest", null)));

        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync("Lost"));
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, await WantedIdAsync()));
        Assert.Equal(HttpStatusCode.NoContent, await GiveUpAsync(Alice));
        Assert.DoesNotContain(await AlertsAsync(Carol), alert => Read(alert).Item1 == "ListingAvailableAgain");
    }

    private Task<Guid> MemberIdAsync(string account) => WithAsync<MembersDbContext, Guid>(
        db => db.Members.Where(member => member.AccountId == account).Select(member => member.Id).SingleAsync());
}
