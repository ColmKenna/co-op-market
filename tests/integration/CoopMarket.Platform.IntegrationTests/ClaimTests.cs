using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice raises a claim about her ladder, and settles it with Bob.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ClaimTests(SqlServerFixture sqlServer) : BorrowedLadderTests(sqlServer)
{
    [Fact]
    public async Task Should_ShowTheClaimToBoth_And_AlertTheBorrowerUntilTheyAnswer()
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(photos: [Photo()]));

        JsonElement claim = await ClaimAsync(Bob);
        Assert.Equal(("Damaged", "Waiting", "Mend it", "Ally"), (
            claim.GetProperty("kind").GetString(), StatusOf(claim), claim.GetProperty("wanted").GetString(),
            claim.GetProperty("memberName").GetString()));
        Assert.False(claim.GetProperty("isYours").GetBoolean());
        Assert.Equal(TimeSpan.FromDays(7), claim.GetProperty("answerByUtc").GetDateTimeOffset() - claim.GetProperty("raisedAtUtc").GetDateTimeOffset());
        JsonElement statement = Assert.Single(claim.GetProperty("statements").EnumerateArray());
        Assert.Equal("A rung broke", statement.GetProperty("text").GetString());
        Assert.Single(statement.GetProperty("photoIds").EnumerateArray());
        Assert.Equal(("ClaimRaised", ClaimId, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Bob, "urgent"))));
        foreach (HttpClient client in new[] { Alice, Bob })
        {
            Assert.Single((await ExchangeAsync(client)).GetProperty("claims").EnumerateArray());
            Assert.True(Assert.Single(await RequestsAsync(client)).GetProperty("hasOpenClaim").GetBoolean());
            Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(client, "Let's talk"));
        }

        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob));

        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Contains(("ClaimDisputed", ClaimId, "Ladder", "Bobby"), (await AlertsAsync(Alice)).Select(Read));
        claim = await ClaimAsync(Alice);
        Assert.Equal("Disputed", StatusOf(claim));
        Assert.Equal([true, false], claim.GetProperty("statements").EnumerateArray().Select(said => said.GetProperty("isYours").GetBoolean()));
        Assert.Equal(HttpStatusCode.Conflict, await DisputeAsync(Bob)); // says it only once
    }

    [Fact]
    public async Task Should_AllowAClaim_OnlyWhileItFits()
    {
        Assert.Equal(HttpStatusCode.Conflict, await RaiseAsync()); // not lent yet
        await HandOverAsync();
        Assert.Equal(["Damaged", "Lost"], await PossibleAsync(Alice));
        Assert.Empty(await PossibleAsync(Bob));
        Assert.Equal(HttpStatusCode.Conflict, await RaiseAsync("NotReturned"));

        Clock.Advance(TimeSpan.FromDays(11));
        Assert.Equal(["Damaged", "Lost", "NotReturned"], await PossibleAsync(Alice));
        Assert.Empty((await ExchangeAsync(Alice)).GetProperty("claims").EnumerateArray()); // none starts by itself

        await ReturnAsync(Alice);
        Assert.Equal(["Damaged"], await PossibleAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await RaiseAsync("Lost"));
        Clock.Advance(TimeSpan.FromDays(14));
        Assert.Empty(await PossibleAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await RaiseAsync());
    }

    [Fact]
    public async Task Should_CloseTheClaimWithWhatWasAgreed_When_TheBorrowerAccepts()
    {
        await HandOverAsync();
        await RaiseAsync();
        Guid seen = await WantedIdAsync();
        Assert.Equal(HttpStatusCode.NoContent, await AskForAsync(Alice, "Pay 20 euro"));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Bob, seen)); // Bob hadn't seen the change

        Guid wanted = await WantedIdAsync();
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, wanted));
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, wanted)); // a second click

        JsonElement claim = await ClaimAsync(Alice);
        Assert.Equal(("Settled", "Pay 20 euro"), (StatusOf(claim), claim.GetProperty("wanted").GetString()));
        Assert.Single(await AlertsAsync(Alice), alert => Read(alert) == ("ClaimSettled", ClaimId, "Ladder", "Bobby"));
        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Equal(HttpStatusCode.Conflict, await AskForAsync(Alice, "Pay 50 euro"));
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await RaiseAsync(id: Guid.NewGuid())); // the same again
        Assert.Equal(["Lost"], await PossibleAsync(Alice));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
        Guid bob = (await RequestAsync(Alice)).GetProperty("memberId").GetGuid();
        Assert.DoesNotContain("laim", (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{bob}")).GetRawText());
    }

    [Fact]
    public async Task Should_LetTheOwnerWithdraw_And_ClaimAgain()
    {
        await HandOverAsync();
        await RaiseAsync();
        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Alice));
        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Alice));

        Assert.Equal("Withdrawn", StatusOf(await ClaimAsync(Bob)));
        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Equal(("ClaimWithdrawn", ClaimId, "Ladder", "Ally"), Read((await AlertsAsync(Bob))[0]));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Bob, await WantedIdAsync()));
        Assert.Equal(HttpStatusCode.Conflict, await DisputeAsync(Bob));
        Assert.False((await ExchangeAsync(Alice)).GetProperty("canGiveUp").GetBoolean()); // nothing was dealt with
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(id: Guid.NewGuid()));
    }

    [Fact]
    public async Task Should_HoldBackReviews_While_AClaimIsOpen()
    {
        await HandOverAsync();
        await ReturnAsync(Alice);
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Bob, "Fine"));
        await RaiseAsync();

        Assert.Equal(HttpStatusCode.Conflict, await ReviewAsync(Bob, "Changed my mind"));
        Assert.Equal(HttpStatusCode.Conflict, await ReviewAsync(Alice, "Broke it"));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, "Sorry")); // though the loan is over

        await AcceptAsync(Bob, await WantedIdAsync());

        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Bob, "Changed my mind"));
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Alice, "Broke it, mended it"));
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, "Bye"));
        Assert.Empty(await RequestsAsync(Bob));
    }

    [Fact]
    public async Task Should_KeepTheClaimOpen_When_TheLoanIsExtendedOrReturned()
    {
        await HandOverAsync();
        Clock.Advance(TimeSpan.FromDays(11));
        await RaiseAsync("NotReturned");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/due-date", new { dueOn = "2026-07-20" })));
        Assert.Equal("Waiting", StatusOf(await ClaimAsync(Bob)));

        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));

        Assert.Equal("Completed", await ExchangeStatusAsync());
        Assert.Equal("Waiting", StatusOf(await ClaimAsync(Bob)));
        Assert.Contains(("ClaimRaised", ClaimId, "Ladder", "Ally"), (await AlertsAsync(Bob, "urgent")).Select(Read));
        Assert.True(Assert.Single(await RequestsAsync(Alice)).GetProperty("hasOpenClaim").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob));
    }

    [Fact]
    public async Task Should_EndTheLoan_When_TheItemIsNotComingBack()
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.Conflict, await GiveUpAsync(Alice));
        await RaiseAsync("Lost");
        Assert.Equal(HttpStatusCode.Conflict, await GiveUpAsync(Alice));
        await AcceptAsync(Bob, await WantedIdAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await GiveUpAsync(Bob));
        Assert.True((await ExchangeAsync(Alice)).GetProperty("canGiveUp").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await GiveUpAsync(Alice));
        Assert.Equal(HttpStatusCode.NoContent, await GiveUpAsync(Alice));

        Assert.Equal("NotReturned", await ExchangeStatusAsync());
        Assert.Contains(("LoanGivenUp", RequestId, "Ladder", "Ally"), (await AlertsAsync(Bob)).Select(Read));
        JsonElement listing = await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        Assert.False(listing.GetProperty("isAvailable").GetBoolean());
        Assert.False(listing.GetProperty("isPromised").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await ReturnAsync(Alice));
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Bob, "Sorry"));

        Clock.Advance(TimeSpan.FromDays(12));
        await Task.Delay(1000);
        Assert.DoesNotContain(await AlertsAsync(Bob), alert => Read(alert).Item1 is "LoanDueSoon" or "BorrowedOverdue" or "LentOverdue");
        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Empty(await AlertsAsync(Alice, "urgent"));
    }

    [Fact]
    public async Task Should_KeepOthersOutOfAClaimAndItsPhotos()
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await RaiseAsync(client: Bob));
        Assert.Equal(HttpStatusCode.Forbidden, await RaiseAsync(client: Carol));
        await RaiseAsync(photos: [[.. Photo(), .. "taken at home"u8]]);
        await DisputeAsync(Bob, photos: [Photo()]);
        JsonElement[] statements = [.. (await ClaimAsync(Alice)).GetProperty("statements").EnumerateArray()];
        string[] photos = [.. statements.Select(said => $"/photos/{said.GetProperty("photoIds")[0].GetGuid()}")];

        foreach (string path in photos)
        {
            foreach (HttpClient client in new[] { Alice, Bob })
            {
                using HttpResponseMessage response = await client.GetAsync($"/api/v1/claims/{ClaimId}{path}");
                Assert.True(response.Headers.CacheControl!.NoStore);
                byte[] photo = await response.Content.ReadAsByteArrayAsync();
                Assert.NotNull(SKBitmap.Decode(photo));
                Assert.Equal(-1, photo.AsSpan().IndexOf("taken at home"u8));
            }
        }

        foreach (string path in photos.Append(""))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.GetAsync($"/api/v1/claims/{ClaimId}{path}")));
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(OpenVisitor().GetAsync($"/api/v1/claims/{ClaimId}{path}")));
        }

        // Each of the two can do only their own part.
        Guid wanted = await WantedIdAsync();
        foreach (HttpClient client in new[] { Alice, Carol })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await AcceptAsync(client, wanted));
            Assert.Equal(HttpStatusCode.Forbidden, await DisputeAsync(client));
        }

        foreach (HttpClient client in new[] { Bob, Carol })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await AskForAsync(client, "Nothing"));
            Assert.Equal(HttpStatusCode.Forbidden, await WithdrawAsync(client));
        }

        List<byte[]> stored = await WithAsync<ExchangesDbContext, List<byte[]>>(db => db.ClaimPhotos.Select(photo => photo.Content).ToListAsync());
        Assert.Equal(2, stored.Count);
        Assert.All(stored, content => Assert.Null(SKCodec.Create(new MemoryStream(content))));
    }

    [Fact]
    public async Task Should_SayWhatToCorrect()
    {
        await HandOverAsync();
        Assert.Equal(["kind", "text", "wanted"], await ErrorsAsync(TryRaiseAsync(kind: "Stolen", text: " ", wanted: "")));
        Assert.Equal(["text", "wanted"], await ErrorsAsync(TryRaiseAsync(text: new string('x', 2001), wanted: new string('x', 501))));
        Assert.Equal(["photos"], await ErrorsAsync(TryRaiseAsync(photos: [Photo(), Photo(), Photo(), Photo()])));
        Assert.Equal(["photos"], await ErrorsAsync(TryRaiseAsync(photos: ["%PDF-1.7"u8.ToArray()])));
        Assert.Equal(["photos"], await ErrorsAsync(TryRaiseAsync(photos: [new byte[(10 * 1024 * 1024) + 1]])));
        Assert.Empty((await ExchangeAsync(Alice)).GetProperty("claims").EnumerateArray());

        await RaiseAsync();
        Assert.Equal(["text"], await ErrorsAsync(TryDisputeAsync(Bob, text: " ")));
        Assert.Equal(["wanted"], await ErrorsAsync(Alice.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/wanted", new { wanted = " " })));
        Assert.Equal("Waiting", StatusOf(await ClaimAsync(Bob)));
    }

    [Fact]
    public async Task Should_KeepOneClaimOpen_When_SeveralAreRaisedAtOnce()
    {
        await HandOverAsync();
        HttpStatusCode[] same = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RaiseAsync()));
        Assert.All(same, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Single(await AlertsAsync(Bob, "urgent"));
        await WithdrawAsync(Alice);

        HttpStatusCode[] different = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RaiseAsync(id: Guid.NewGuid())));
        Assert.Single(different, answer => answer == HttpStatusCode.NoContent);
        Assert.Equal(3, different.Count(answer => answer == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Should_LetOnlyOneCount_When_BothActAtTheSameMoment()
    {
        await HandOverAsync();
        await RaiseAsync();
        Guid wanted = await WantedIdAsync();

        Task<HttpStatusCode> accepting = AcceptAsync(Bob, wanted), withdrawing = WithdrawAsync(Alice);
        await Task.WhenAll(accepting, withdrawing);

        Assert.Contains((await accepting, await withdrawing, StatusOf(await ClaimAsync(Bob))), new[]
        {
            (HttpStatusCode.NoContent, HttpStatusCode.Conflict, "Settled"), (HttpStatusCode.Conflict, HttpStatusCode.NoContent, "Withdrawn")
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_LetASuspendedMemberSettle_ButNotRaiseAClaim(bool isOwner)
    {
        await HandOverAsync();
        await ReturnAsync(Alice);
        if (!isOwner)
            await RaiseAsync();
        Guid member = (await RequestAsync(isOwner ? Bob : Alice)).GetProperty("memberId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(SignInAs("root", "SysAdmin").PutAsJsonAsync(
            $"/api/v1/suspensions/{Guid.NewGuid()}", new { memberId = member, reason = "You sold a drill" })));

        if (isOwner)
        {
            Assert.Equal(HttpStatusCode.Forbidden, await RaiseAsync());
            return;
        }

        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, "I will mend it"));
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob));
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, await WantedIdAsync()));
    }

    [Fact]
    public async Task Should_DeleteAClaimSixYearsAfterItClosed()
    {
        await HandOverAsync();
        await RaiseAsync(photos: [Photo()]);
        Clock.Advance(TimeSpan.FromDays(10));
        await WithdrawAsync(Alice);
        Clock.Advance(TimeSpan.FromDays((6 * 365) - 3));
        await Task.Delay(1000);
        Assert.Equal(1, await CountAsync());

        Clock.Advance(TimeSpan.FromDays(6));
        await WaitForAsync(async () => await CountAsync() == 0);
        Assert.Equal(0, await WithAsync<ExchangesDbContext, int>(db => db.ClaimPhotos.CountAsync()));

        Task<int> CountAsync() => WithAsync<ExchangesDbContext, int>(db => db.Claims.CountAsync());
    }
}
