using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers members who block others. The blocked one must not find out.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class BlockTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private Guid _alice, _bob;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        (_alice, _bob) = (await MemberIdAsync("alice"), await MemberIdAsync("bob"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepEitherFromAskingTheOther_UntilUnblocked(bool isByOwner)
    {
        (HttpClient blocker, Guid blocked) = isByOwner ? (Alice, _bob) : (Bob, _alice);
        Assert.Equal((true, 1, true), await SeenByAsync(Bob));

        Assert.Equal(HttpStatusCode.NoContent, await BlockAsync(blocker, blocked));
        Assert.Equal(HttpStatusCode.NoContent, await BlockAsync(blocker, blocked)); // the same form, sent twice

        Assert.Equal((false, 0, false), await SeenByAsync(Bob));
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Bob));
        Assert.Equal((true, 1, true), await SeenByAsync(Carol));
        Assert.Equal((true, 1, true), await SeenByAsync(Alice));
        Assert.Equal(1, await CountNearbyAsync(OpenVisitor()));
        Assert.Empty(await AlertsAsync(Alice));
        Assert.Empty(await AlertsAsync(Bob));

        Assert.Equal(HttpStatusCode.NoContent, await UnblockAsync(blocker, blocked));
        Assert.Equal(HttpStatusCode.NoContent, await UnblockAsync(blocker, blocked));
        Assert.Equal((true, 1, true), await SeenByAsync(Bob));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob));
    }

    [Fact]
    public async Task Should_ListWhomTheMemberBlocked_And_TellNobodyElse()
    {
        await BlockAsync(Alice, _bob);

        JsonElement block = Assert.Single(await BlocksAsync(Alice));
        Assert.Equal((_bob, "Bobby"), (block.GetProperty("memberId").GetGuid(), block.GetProperty("memberName").GetString()));
        Assert.True(await IsBlockedByAsync(Alice, _bob));
        Assert.False(await IsBlockedByAsync(Bob, _alice));
        Assert.False(await IsBlockedByAsync(Carol, _bob));
        Assert.Empty(await BlocksAsync(Bob));

        // Only whoever blocked can end it.
        Assert.Equal(HttpStatusCode.NoContent, await UnblockAsync(Bob, _alice));
        Assert.Single(await BlocksAsync(Alice));
        Assert.Equal(HttpStatusCode.NoContent, await UnblockAsync(Alice, _bob));
        Assert.Empty(await BlocksAsync(Alice));
    }

    [Fact]
    public async Task Should_DeclineAnOpenRequestLikeAnyOther_When_ItsOwnerBlocksTheSeeker()
    {
        await AskAsync(Bob);
        await AskAsync(Carol, Guid.NewGuid());

        await BlockAsync(Alice, _bob);

        Assert.Equal("Declined", await StatusAsync());
        Assert.Equal(("RequestDeclined", RequestId, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Bob))));
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(Alice, accept: true));
        Assert.Single(await RequestsAsync(Carol));
        Assert.Empty(await RequestsAsync(Bob));
    }

    [Fact]
    public async Task Should_WithdrawAnOpenRequestSilently_When_TheSeekerBlocksItsOwner()
    {
        await AskAsync(Bob);
        int before = (await AlertsAsync(Alice)).Length;

        await BlockAsync(Bob, _alice);

        Assert.Equal("MemberUnavailable", await StatusAsync());
        Assert.Equal(before, (await AlertsAsync(Alice)).Length);
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(Alice, accept: true));
    }

    [Theory]
    [InlineData("Arranging")]
    [InlineData("Agreed")]
    [InlineData("OnLoan")]
    public async Task Should_LetWhatIsUnderWayFinish(string status)
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        if (status == "Agreed")
            await AgreeOnAsync("Eggs");
        else if (status == "OnLoan")
            await HandOverAsync();

        await BlockAsync(Alice, _bob);

        Assert.Equal(status, await ExchangeStatusAsync());
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, "When does it suit you?"));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Alice, "On Saturday"));
        Assert.Contains(await AlertsAsync(Alice), alert => Read(alert).Item1 == "MessageReceived");
        if (status == "OnLoan")
            Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));
        else
            Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, "Changed my mind"));

        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, "One more thing"));
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Bob, Guid.NewGuid()));
        Assert.Equal((false, 0, false), await SeenByAsync(Bob));
    }

    [Fact]
    public async Task Should_KeepAVouchByTheBlockedMemberOutOfSight_WithoutTellingThem()
    {
        await VerifyAsync(_bob);
        await VerifyAsync(_alice);
        await StatusOfAsync(Alice.PutAsync($"/api/v1/members/{_bob}/vouch", null));

        await BlockAsync(Alice, _bob);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsync($"/api/v1/members/{_alice}/vouch", null)));

        Assert.Equal((1, "Given"), await VouchesAsync(Bob, _alice));
        Assert.Equal((0, "None"), await VouchesAsync(Alice, _alice));
        Assert.Equal((0, "NeedsVerification"), await VouchesAsync(Carol, _alice));
        Assert.Equal((0, "None"), await VouchesAsync(Alice, _bob)); // the blocker's own vouch is gone
        Assert.DoesNotContain(await AlertsAsync(Alice), alert => Read(alert).Item1 == "VouchReceived");
    }

    [Fact]
    public async Task Should_RefuseOneselfStrangersAndVisitors()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await BlockAsync(Bob, _bob));
        Assert.Equal(HttpStatusCode.NotFound, await BlockAsync(Bob, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, await BlockAsync(SignInAs("nobody", ""), _alice));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(SignInAs("nobody", "").GetAsync("/api/v1/members/me/blocks")));
        Assert.Equal(HttpStatusCode.Unauthorized, await BlockAsync(OpenVisitor(), _alice));
        Assert.Equal(HttpStatusCode.Unauthorized, await UnblockAsync(OpenVisitor(), _alice));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(OpenVisitor().GetAsync("/api/v1/members/me/blocks")));
    }

    [Fact]
    public async Task Should_BlockOnce_When_SentTogether()
    {
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => BlockAsync(Alice, _bob)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Single(await BlocksAsync(Alice));
    }

    private static Task<HttpStatusCode> BlockAsync(HttpClient client, Guid memberId) =>
        StatusOfAsync(client.PutAsync($"/api/v1/members/{memberId}/block", null));

    private static Task<HttpStatusCode> UnblockAsync(HttpClient client, Guid memberId) =>
        StatusOfAsync(client.DeleteAsync($"/api/v1/members/{memberId}/block"));

    private static async Task<JsonElement[]> BlocksAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/blocks")).EnumerateArray()];

    private static async Task<bool> IsBlockedByAsync(HttpClient viewer, Guid memberId) =>
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/members/{memberId}")).GetProperty("isBlockedByYou").GetBoolean();

    /// <returns>Whether Alice's ladder is available, how many listings are near Cork, and whether it is available on her profile.</returns>
    private async Task<(bool, int, bool)> SeenByAsync(HttpClient viewer) => (
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")).GetProperty("isAvailable").GetBoolean(),
        await CountNearbyAsync(viewer),
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/listings?memberId={_alice}")).GetProperty("listings")[0]
        .GetProperty("isAvailable").GetBoolean());

    private static async Task<int> CountNearbyAsync(HttpClient viewer) =>
        (await viewer.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=10")).GetProperty("listings").GetArrayLength();

    private static async Task<(int, string?)> VouchesAsync(HttpClient viewer, Guid memberId)
    {
        JsonElement vouches = (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/members/{memberId}")).GetProperty("vouches");
        return (vouches.GetProperty("count").GetInt32(), vouches.GetProperty("yours").GetString());
    }

    private Task<Guid> MemberIdAsync(string account) => WithAsync<MembersDbContext, Guid>(
        db => db.Members.Where(member => member.AccountId == account).Select(member => member.Id).SingleAsync());

    private Task<int> VerifyAsync(Guid memberId) => WithAsync<MembersDbContext, int>(db =>
    {
        DateTimeOffset now = Clock.GetUtcNow();
        var verification = new Verification { Id = Guid.NewGuid(), MemberId = memberId, Kind = VerificationKind.Identity, SentAtUtc = now };
        verification.Close(VerificationStatus.Approved, now, "admin");
        db.Verifications.Add(verification);
        return db.SaveChangesAsync();
    });
}
