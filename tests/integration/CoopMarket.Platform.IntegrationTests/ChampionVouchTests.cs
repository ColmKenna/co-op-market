using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers Community Champion designation, newcomer vouches, and automatic withdrawal on suspension (US-042).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ChampionVouchTests(SqlServerFixture sqlServer) : BorrowedLadderTests(sqlServer)
{
    private Guid _alice, _bob, _carol;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        (_alice, _bob, _carol) = (await MemberIdAsync("alice"), await MemberIdAsync("bob"), await MemberIdAsync("carol"));
    }

    [Fact]
    public async Task Should_IssueChampionVouchForNewcomer_And_WithdrawItPermanentlyOnSuspension()
    {
        HttpClient admin = SignInAs("admin", "SysAdmin");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Bob.PutAsJsonAsync($"/api/v1/members/{_bob}/champion", new { isChampion = true })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PutAsJsonAsync($"/api/v1/members/{_bob}/champion", new { isChampion = true })));

        JsonElement bobProfile = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_bob}");
        Assert.True(bobProfile.GetProperty("isCommunityChampion").GetBoolean());

        // Carol is a newcomer with zero completed exchanges; Bob vouches as a Community Champion.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsync($"/api/v1/members/{_carol}/vouch", null)));

        JsonElement vouches = (await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_carol}")).GetProperty("vouches");
        Assert.Equal(1, vouches.GetProperty("count").GetInt32());
        JsonElement shown = Assert.Single(vouches.GetProperty("shown").EnumerateArray());
        Assert.True(shown.GetProperty("isChampion").GetBoolean());
        Assert.False(shown.GetProperty("isWithdrawn").GetBoolean());

        // Suspending Carol permanently withdraws Bob's Champion vouch (and drops active count to 0).
        Guid suspensionId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PutAsJsonAsync(
            $"/api/v1/suspensions/{suspensionId}", new { memberId = _carol, reason = "Repeated misuse" })));

        // Reinstate Carol: the withdrawn Champion vouch remains visible as withdrawn and excluded from active count.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PostAsync($"/api/v1/suspensions/{suspensionId}/ending", null)));

        JsonElement afterReinstate = (await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_carol}")).GetProperty("vouches");
        Assert.Equal(0, afterReinstate.GetProperty("count").GetInt32());
        JsonElement withdrawn = Assert.Single(afterReinstate.GetProperty("shown").EnumerateArray());
        Assert.True(withdrawn.GetProperty("isChampion").GetBoolean());
        Assert.True(withdrawn.GetProperty("isWithdrawn").GetBoolean());
        Assert.Equal("None", (await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_carol}")).GetProperty("vouches").GetProperty("yours").GetString());
    }

    [Fact]
    public async Task Should_IssueOrdinaryVouch_When_SubjectHasCompletedExchange()
    {
        HttpClient admin = SignInAs("admin", "SysAdmin");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PutAsJsonAsync($"/api/v1/members/{_carol}/champion", new { isChampion = true })));
        await WithAsync<MembersDbContext, int>(db =>
        {
            DateTimeOffset now = Clock.GetUtcNow();
            var verification = new Verification { Id = Guid.NewGuid(), MemberId = _carol, Kind = VerificationKind.Identity, SentAtUtc = now };
            verification.Close(VerificationStatus.Approved, now, "admin");
            db.Verifications.Add(verification);
            return db.SaveChangesAsync();
        });

        // Alice completes an exchange with Bob so Alice is no longer a newcomer.
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.PutAsync($"/api/v1/members/{_alice}/vouch", null)));
        JsonElement vouches = (await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_alice}")).GetProperty("vouches");
        Assert.Equal(1, vouches.GetProperty("count").GetInt32());
        JsonElement shown = Assert.Single(vouches.GetProperty("shown").EnumerateArray());
        Assert.False(shown.GetProperty("isChampion").GetBoolean());
        Assert.False(shown.GetProperty("isWithdrawn").GetBoolean());
    }

    private Task<Guid> MemberIdAsync(string account) => WithAsync<MembersDbContext, Guid>(
        db => db.Members.Where(member => member.AccountId == account).Select(member => member.Id).SingleAsync());
}
