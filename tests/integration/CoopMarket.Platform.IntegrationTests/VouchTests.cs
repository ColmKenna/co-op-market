using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers verified members who vouch for others. Bob is verified, and Carol isn't.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class VouchTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private Guid _alice, _bob, _carol;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        (_alice, _bob, _carol) = (await MemberIdAsync("alice"), await MemberIdAsync("bob"), await MemberIdAsync("carol"));
        await VerifyAsync(_bob);
    }

    [Fact]
    public async Task Should_ShowTheVouchWithItsAuthor_UntilItIsWithdrawn()
    {
        Assert.Equal((0, "Possible"), await SeenByAsync(Bob));

        Assert.Equal(HttpStatusCode.NoContent, await VouchAsync(Bob, _alice));
        Assert.Equal(HttpStatusCode.NoContent, await VouchAsync(Bob, _alice)); // the same form, sent twice

        JsonElement vouch = Assert.Single((await VouchesAsync(Carol)).GetProperty("shown").EnumerateArray());
        Assert.Equal((_bob, "Bobby"), (vouch.GetProperty("authorId").GetGuid(), vouch.GetProperty("authorName").GetString()));
        Assert.Equal((1, "Given"), await SeenByAsync(Bob));
        Assert.Equal((1, "None"), await SeenByAsync(Alice));
        Assert.Equal(("VouchReceived", _alice, "", "Bobby"), Read(Assert.Single(await AlertsAsync(Alice))));
        await AskAsync(Carol);
        Assert.Equal(1, (await RequestAsync(Carol)).GetProperty("vouchCount").GetInt32());
        Assert.Equal(0, (await RequestAsync(Alice)).GetProperty("vouchCount").GetInt32());
        Assert.Equal(1, await CountOnListingAsync());

        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Bob, _alice));
        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Bob, _alice));

        Assert.Equal((0, "Possible"), await SeenByAsync(Bob));
        Assert.Equal(0, await CountOnListingAsync());
    }

    [Fact]
    public async Task Should_WantTheAuthorToBeVerified()
    {
        Assert.Equal((0, "NeedsVerification"), await SeenByAsync(Carol));
        Assert.Equal(HttpStatusCode.Conflict, await VouchAsync(Carol, _alice));

        await VerifyAsync(_carol, VerificationStatus.Rejected);
        Assert.Equal(HttpStatusCode.Conflict, await VouchAsync(Carol, _alice));
        Assert.Equal((0, "NeedsVerification"), await SeenByAsync(Carol));
        Assert.Empty(await AlertsAsync(Alice));

        await VerifyAsync(_carol);
        Assert.Equal(HttpStatusCode.NoContent, await VouchAsync(Carol, _alice));
        Assert.Equal((1, "Given"), await SeenByAsync(Carol));
    }

    [Fact]
    public async Task Should_RefuseOneselfStrangersAndVisitors()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await VouchAsync(Bob, _bob));
        Assert.Equal(HttpStatusCode.NotFound, await VouchAsync(Bob, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, await VouchAsync(SignInAs("nobody", ""), _alice));
        Assert.Equal(HttpStatusCode.Unauthorized, await VouchAsync(OpenVisitor(), _alice));
        Assert.Equal(HttpStatusCode.Unauthorized, await WithdrawAsync(OpenVisitor(), _alice));
        Assert.Equal((0, "Possible"), await SeenByAsync(Bob));
    }

    [Fact]
    public async Task Should_WithdrawOnlyTheOwnVouch()
    {
        await VouchAsync(Bob, _alice);

        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Carol, _alice));

        Assert.Equal((1, "Given"), await SeenByAsync(Bob));
    }

    [Fact]
    public async Task Should_KeepOneVouch_When_SentTogether()
    {
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => VouchAsync(Bob, _alice)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal((1, "Given"), await SeenByAsync(Bob));
        Assert.Single(await AlertsAsync(Alice));
    }

    [Fact]
    public async Task Should_HideTheVouchesOfASuspendedMember_UntilTheyAreReinstated()
    {
        await VouchAsync(Bob, _alice);
        HttpClient administrator = SignInAs("admin", "SysAdmin");
        var suspension = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(administrator.PutAsJsonAsync(
            $"/api/v1/suspensions/{suspension}", new { memberId = _bob, reason = "Sold a borrowed drill" })));

        Assert.Equal((0, "NeedsVerification"), await SeenByAsync(Carol));
        Assert.Equal(0, await CountOnListingAsync());
        Assert.Equal((0, "None"), await SeenByAsync(Bob));
        Assert.Equal(HttpStatusCode.NotFound, await VouchAsync(Carol, _bob));

        await StatusOfAsync(administrator.PostAsync($"/api/v1/suspensions/{suspension}/ending", null));
        Assert.Equal((1, "Given"), await SeenByAsync(Bob));
    }

    [Fact]
    public async Task Should_NameTheViewerFirst_And_CountTheRest_When_ThereAreMany()
    {
        await VouchAsync(Bob, _alice);
        await WithAsync<MembersDbContext, int>(db =>
        {
            for (int i = 0; i < Vouches.MaxShown; i++)
            {
                var author = new Member { Id = Guid.NewGuid(), AccountId = $"extra{i}", DisplayName = $"Extra {i}", JoinedAtUtc = Clock.GetUtcNow() };
                db.Members.Add(author);
                db.Vouches.Add(new Vouch { AuthorId = author.Id, SubjectId = _alice, CreatedAtUtc = Clock.GetUtcNow() });
            }

            return db.SaveChangesAsync();
        });

        Assert.Equal((Vouches.MaxShown + 1, Vouches.MaxShown, "Bobby"), await ReadAsync(Bob));
        Assert.Equal((Vouches.MaxShown + 1, Vouches.MaxShown, $"Extra {Vouches.MaxShown - 1}"), await ReadAsync(Carol));

        async Task<(int, int, string?)> ReadAsync(HttpClient viewer)
        {
            JsonElement vouches = await VouchesAsync(viewer), shown = vouches.GetProperty("shown");
            return (vouches.GetProperty("count").GetInt32(), shown.GetArrayLength(), shown[0].GetProperty("authorName").GetString());
        }
    }

    private static Task<HttpStatusCode> VouchAsync(HttpClient client, Guid memberId) =>
        StatusOfAsync(client.PutAsync($"/api/v1/members/{memberId}/vouch", null));

    private static Task<HttpStatusCode> WithdrawAsync(HttpClient client, Guid memberId) =>
        StatusOfAsync(client.DeleteAsync($"/api/v1/members/{memberId}/vouch"));

    /// <returns>Who vouches for Alice.</returns>
    private async Task<JsonElement> VouchesAsync(HttpClient viewer) =>
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_alice}")).GetProperty("vouches");

    private async Task<(int Count, string? Yours)> SeenByAsync(HttpClient viewer)
    {
        JsonElement vouches = await VouchesAsync(viewer);
        return (vouches.GetProperty("count").GetInt32(), vouches.GetProperty("yours").GetString());
    }

    private async Task<int> CountOnListingAsync() =>
        (await OpenVisitor().GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")).GetProperty("vouchCount").GetInt32();

    private Task<Guid> MemberIdAsync(string account) => WithAsync<MembersDbContext, Guid>(
        db => db.Members.Where(member => member.AccountId == account).Select(member => member.Id).SingleAsync());

    private Task<int> VerifyAsync(Guid memberId, VerificationStatus status = VerificationStatus.Approved) =>
        WithAsync<MembersDbContext, int>(db =>
        {
            DateTimeOffset now = Clock.GetUtcNow();
            var verification = new Verification
            {
                Id = Guid.NewGuid(), MemberId = memberId, Kind = VerificationKind.Identity, SentAtUtc = now
            };
            verification.Close(status, now, "admin");
            db.Verifications.Add(verification);
            return db.SaveChangesAsync();
        });
}
