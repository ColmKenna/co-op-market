using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Photos;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers how members send evidence, and how administrators decide and delete it.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class VerificationTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string Queue = "/api/v1/verifications";
    private const string Own = "/api/v1/members/me/verifications";
    private const string FullName = "Alice Ní Bhriain";

    private HttpClient _administrator = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SetAreaAsync(Alice, "Cork");
        _administrator = SignInAs("admin", "SysAdmin");
    }

    [Fact]
    public async Task Should_JoinTheQueueAndSayPending_When_EvidenceIsSent()
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(Alice, "Address", id));
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(Alice, "Address", id)); // the same form, sent twice

        JsonElement waiting = Assert.Single(await QueueAsync());
        Assert.Equal((id, "Ally", "Address", "Cork", false, false), (
            Id(waiting), waiting.GetProperty("memberName").GetString(), waiting.GetProperty("kind").GetString(),
            waiting.GetProperty("place").GetString(), waiting.GetProperty("isNewAddress").GetBoolean(), waiting.GetProperty("isLate").GetBoolean()));
        JsonElement profile = await ProfileAsync();
        Assert.True(profile.GetProperty("isVerificationPending").GetBoolean());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("verification").ValueKind);
        Assert.Equal("Pending", (await LatestAsync()).GetProperty("status").GetString());
        Assert.Equal(FullName, (await SubmissionAsync(id)).GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task Should_KeepOneSubmission_When_TwoArriveTogether()
    {
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(Alice)));

        Assert.Single(answers, HttpStatusCode.NoContent);
        Assert.Equal(3, answers.Count(answer => answer == HttpStatusCode.Conflict));
        Assert.Single(await QueueAsync());
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(Alice, "Address"));
        Assert.Equal(1, await CountPicturesAsync());
    }

    [Fact]
    public async Task Should_RefuseWhatIsNotUsableEvidence()
    {
        byte[] picture = Picture();
        Assert.Equal(["photos"], await ErrorsAsync(TrySendAsync(Alice, photos: [])));
        Assert.Equal(["photos"], await ErrorsAsync(TrySendAsync(Alice, photos: [picture, picture, picture, picture])));
        Assert.Equal(["photos"], await ErrorsAsync(TrySendAsync(Alice, photos: [picture, "%PDF-1.7"u8.ToArray()])));
        Assert.Equal(["photos"], await ErrorsAsync(TrySendAsync(Alice, photos: [new byte[(10 * 1024 * 1024) + 1]])));
        Assert.Equal(["kind"], await ErrorsAsync(TrySendAsync(Alice, kind: "Age")));
        Assert.Equal(["kind"], await ErrorsAsync(TrySendAsync(Alice, kind: "99")));
        Assert.Equal(["fullName"], await ErrorsAsync(TrySendAsync(Alice, fullName: " ")));
        Assert.Equal(["fullName"], await ErrorsAsync(TrySendAsync(Alice, fullName: new string('x', Verification.FullNameMaxLength + 1))));
        Assert.Equal(["fullName", "kind", "photos"], await ErrorsAsync(TrySendAsync(Alice, kind: "99", fullName: " ", photos: [])));
        Assert.Equal(["kind"], await ErrorsAsync(TrySendAsync(Bob, kind: "Address"))); // has no town
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(_administrator)); // has no profile
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(OpenVisitor()));
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task Should_StorePicturesWithoutHiddenDataOrPlainText()
    {
        var id = Guid.NewGuid();
        // Text after the end of a picture survives copying, but not redrawing.
        await TrySendAsync(Alice, id: id, photos: [[.. Picture(), .. "taken at home"u8]]);

        EvidencePicture stored = await WithAsync<MembersDbContext, EvidencePicture>(db => db.EvidencePictures.AsNoTracking().SingleAsync());
        byte[] name = (await WithAsync<MembersDbContext, Verification>(db => db.Verifications.AsNoTracking().SingleAsync())).FullName!;
        byte[] picture = await PictureAsync(id, stored.Id);

        using SKCodec? unreadable = SKCodec.Create(new MemoryStream(stored.Content));
        Assert.Null(unreadable);
        Assert.NotNull(SKBitmap.Decode(picture));
        Assert.Equal(-1, picture.AsSpan().IndexOf("taken at home"u8));
        Assert.Equal(-1, name.AsSpan().IndexOf("Alice"u8));

        var otherKey = new EvidenceVault(Options.Create(new VerificationOptions { EvidenceKey = new string('x', 32) }));
        var rightKey = new EvidenceVault(Options.Create(new VerificationOptions { EvidenceKey = ApiFactory.EvidenceKey }));
        Assert.Null(otherKey.Open(stored.Content, stored.Id));
        Assert.Null(rightKey.Open(stored.Content, id)); // belongs to something else
        Assert.Equal(picture, rightKey.Open(stored.Content, stored.Id));
    }

    [Theory]
    [InlineData("Identity")]
    [InlineData("Address")]
    public async Task Should_ShowWhatWasVerifiedAndWhen_When_Approved(string kind)
    {
        Guid id = await SendNewAsync(kind);
        Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync(id, isApproved: true));

        await AskAsync(Bob);
        JsonElement listing = await OpenVisitor().GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        JsonElement nearby = await OpenVisitor().GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=10");
        foreach (JsonElement seen in new[] { await ProfileAsync(), listing, nearby.GetProperty("listings")[0], await RequestAsync(Bob) })
        {
            JsonElement summary = seen.GetProperty("verification");
            Assert.Equal(kind == "Identity", summary.GetProperty("identityAtUtc").ValueKind != JsonValueKind.Null);
            Assert.Equal(kind == "Address", summary.GetProperty("addressAtUtc").ValueKind != JsonValueKind.Null);
            Assert.Equal(new DateOnly(2026, 7, 2), DateOnly.FromDateTime(
                summary.GetProperty(kind == "Identity" ? "identityAtUtc" : "addressAtUtc").GetDateTimeOffset().Date));
            Assert.False(summary.GetProperty("hasMoved").GetBoolean());
        }

        Assert.Equal(JsonValueKind.Null, (await RequestAsync(Alice)).GetProperty("verification").ValueKind); // Bob's
        Assert.False((await ProfileAsync()).GetProperty("isVerificationPending").GetBoolean());
        Assert.Equal(("VerificationApproved", await MemberIdAsync(), "", null), Read((await AlertsAsync(Alice)).Single(IsAboutVerification)));
    }

    [Fact]
    public async Task Should_TellTheMemberWhy_And_LetThemTryAgain_When_Rejected()
    {
        Guid id = await SendNewAsync();
        Assert.Equal(["reason"], await ErrorsAsync(TryDecideAsync(id, isApproved: false, " ")));
        Assert.Equal(["reason"], await ErrorsAsync(TryDecideAsync(id, isApproved: false, new string('x', 501))));
        Assert.Equal(["isApproved"], await ErrorsAsync(TryDecideAsync(id, isApproved: null, null)));
        Assert.Equal(1, await CountPicturesAsync());

        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync(id, isApproved: false, " It is blurred. "));

        Assert.Equal("VerificationRejected", Assert.Single(await AlertsAsync(Alice)).GetProperty("kind").GetString());
        JsonElement latest = await LatestAsync();
        Assert.Equal(("Rejected", "It is blurred."), (latest.GetProperty("status").GetString(), latest.GetProperty("reason").GetString()));
        JsonElement profile = await ProfileAsync();
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("verification").ValueKind);
        Assert.DoesNotContain("blurred", profile.GetRawText());

        await SendNewAsync();
        Assert.Single(await QueueAsync());
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("withdraw")]
    [InlineData("expire")]
    public async Task Should_LeaveNoEvidence_When_NothingWaitsAnyMore(string ending)
    {
        Guid id = await SendNewAsync();
        Guid picture = (await SubmissionAsync(id)).GetProperty("pictureIds")[0].GetGuid();

        switch (ending)
        {
            case "approve": await DecideAsync(id, isApproved: true); break;
            case "reject": await DecideAsync(id, isApproved: false, "Blurred"); break;
            case "withdraw": Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Alice, id)); break;
            default:
                Clock.Advance(TimeSpan.FromDays(31));
                await WaitForAsync(async () => await CountPicturesAsync() == 0);
                break;
        }

        Assert.Equal(0, await CountPicturesAsync());
        Assert.Equal(1, await WithAsync<MembersDbContext, int>(db => db.Verifications.CountAsync(verification => verification.FullName == null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(_administrator.GetAsync($"{Queue}/{id}/pictures/{picture}")));
        JsonElement kept = await SubmissionAsync(id);
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("fullName").ValueKind);
        Assert.Empty(kept.GetProperty("pictureIds").EnumerateArray());
        Assert.Empty(await QueueAsync());
        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync(id, isApproved: true));
    }

    [Fact]
    public async Task Should_NotSaveADecision_When_TheEvidenceCannotBeDeleted()
    {
        Guid id = await SendNewAsync();
        await WithAsync<MembersDbContext, int>(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER members.Stuck ON members.EvidencePictures AFTER DELETE AS THROW 50001, 'Stuck', 1;"));

        Assert.Equal(HttpStatusCode.InternalServerError, await DecideAsync(id, isApproved: true));

        Assert.Equal("Pending", (await SubmissionAsync(id)).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, (await ProfileAsync()).GetProperty("verification").ValueKind);
        Assert.Empty(await AlertsAsync(Alice));

        await WithAsync<MembersDbContext, int>(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER members.Stuck"));
        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync(id, isApproved: true));
    }

    [Fact]
    public async Task Should_RecordEveryViewForGood_When_AnAdministratorOpensAPicture()
    {
        Guid id = await SendNewAsync();
        Guid picture = (await SubmissionAsync(id)).GetProperty("pictureIds")[0].GetGuid();
        Assert.Empty(await ViewsAsync());

        using HttpResponseMessage response = await _administrator.GetAsync($"{Queue}/{id}/pictures/{picture}");
        await PictureAsync(id, picture);
        await DecideAsync(id, isApproved: true);

        Assert.True(response.Headers.CacheControl!.NoStore);
        List<EvidenceView> views = await ViewsAsync();
        Assert.Equal(2, views.Count);
        Assert.All(views, view => Assert.Equal((id, picture, "admin"), (view.VerificationId, view.PictureId, view.AccountId)));
        Assert.All(views, view => Assert.Equal(new DateTime(2026, 7, 1), view.AtUtc.Date));
        foreach (string change in new[] { "DELETE FROM members.EvidenceViews", "UPDATE members.EvidenceViews SET AccountId = 'x'" })
        {
            SqlException error = await Assert.ThrowsAsync<SqlException>(
                () => WithAsync<MembersDbContext, int>(db => db.Database.ExecuteSqlRawAsync(change)));
            Assert.Equal(51000, error.Number);
        }
    }

    [Fact]
    public async Task Should_KeepEveryoneButAdministratorsOut()
    {
        Guid id = await SendNewAsync();
        Guid picture = (await SubmissionAsync(id)).GetProperty("pictureIds")[0].GetGuid();
        // Alice sent it, so being an administrator doesn't help her.
        HttpClient[] refused = [Alice, Bob, SignInAs("mod", "Moderator"), SignInAs("alice", "SysAdmin")];

        foreach (HttpClient client in refused)
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.GetAsync($"{Queue}/{id}")));
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.GetAsync($"{Queue}/{id}/pictures/{picture}")));
            Assert.Equal(HttpStatusCode.Forbidden, await DecideAsync(id, isApproved: true, client: client));
        }

        foreach (HttpClient client in refused[..3])
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.GetAsync(Queue)));
        Assert.Empty((await refused[3].GetFromJsonAsync<JsonElement>(Queue)).GetProperty("waiting").EnumerateArray());
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(OpenVisitor().GetAsync($"{Queue}/{id}/pictures/{picture}")));
        Assert.Equal(HttpStatusCode.Forbidden, await WithdrawAsync(Bob, id));
        Assert.Empty(await ViewsAsync());
        Assert.Single(await QueueAsync());
    }

    [Fact]
    public async Task Should_CountOneDecision_When_TwoAdministratorsDecideTogether()
    {
        Guid id = await SendNewAsync();
        HttpClient other = SignInAs("other", "SysAdmin");

        HttpStatusCode[] answers = await Task.WhenAll(
            DecideAsync(id, isApproved: true), DecideAsync(id, isApproved: false, "Blurred", other), WithdrawAsync(Alice, id));

        Assert.Single(answers, HttpStatusCode.NoContent);
        Assert.Equal(2, answers.Count(answer => answer == HttpStatusCode.Conflict));
        string? status = (await SubmissionAsync(id)).GetProperty("status").GetString();
        Assert.Equal(status == "Withdrawn" ? 0 : 1, (await AlertsAsync(Alice)).Length);
    }

    [Fact]
    public async Task Should_ListTheOldestFirst_And_MarkNewAddressesAndLongWaits()
    {
        await DecideAsync(await SendNewAsync("Address"), isApproved: true);
        await SetAreaAsync(Alice, "Galway");
        await SetAreaAsync(Bob, "Cork");
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        await SendAsync(Bob, "Address", first);
        Clock.Advance(TimeSpan.FromDays(3) - TimeSpan.FromHours(1));
        await SendAsync(Alice, "Address", second);
        Assert.False((await QueueAsync())[0].GetProperty("isLate").GetBoolean());

        Clock.Advance(TimeSpan.FromHours(2));
        JsonElement[] queue = await QueueAsync();

        Assert.Equal([first, second], queue.Select(Id));
        Assert.Equal([true, false], queue.Select(waiting => waiting.GetProperty("isLate").GetBoolean()));
        Assert.Equal([false, true], queue.Select(waiting => waiting.GetProperty("isNewAddress").GetBoolean()));
        Assert.Equal(["page"], await ErrorsAsync(_administrator.GetAsync(Queue + "?page=0")));
    }

    [Fact]
    public async Task Should_DeleteEvidenceAndSaySoOnce_When_NobodyDecidesWithin30Days()
    {
        await SendNewAsync();
        Clock.Advance(TimeSpan.FromDays(29));
        await Task.Delay(1000);
        Assert.Equal(1, await CountPicturesAsync());

        Clock.Advance(TimeSpan.FromDays(1));
        await WaitForAsync(async () => (await AlertsAsync(Alice)).Length > 0);
        Clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(1000);

        Assert.Equal("VerificationExpired", Assert.Single(await AlertsAsync(Alice)).GetProperty("kind").GetString());
        Assert.Equal(0, await CountPicturesAsync());
        Assert.Equal("Expired", (await LatestAsync()).GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_SayPreviousAddressUntilTheNewOneIsApproved_When_AMemberMoves(bool isApproved)
    {
        await DecideAsync(await SendNewAsync("Identity"), isApproved: true);
        Clock.Advance(TimeSpan.FromMinutes(1));
        await DecideAsync(await SendNewAsync("Address"), isApproved: true);
        await SetAreaAsync(Alice, "Cork"); // the same town
        Assert.False(await HasMovedAsync());

        await SetAreaAsync(Alice, "Galway");
        Assert.True(await HasMovedAsync());
        Assert.NotEqual(JsonValueKind.Null, (await ProfileAsync()).GetProperty("verification").GetProperty("identityAtUtc").ValueKind);
        await SetAreaAsync(Alice, "Cork"); // coming back needs a new check too
        Assert.True(await HasMovedAsync());

        Clock.Advance(TimeSpan.FromMinutes(1));
        await DecideAsync(await SendNewAsync("Address"), isApproved, "Too old");
        Assert.Equal(!isApproved, await HasMovedAsync());
    }

    [Fact]
    public async Task Should_VerifyOnlyThePreviousAddress_When_TheMemberMovesWhileTheyWait()
    {
        Guid id = await SendNewAsync("Address");
        await SetAreaAsync(Alice, "Galway");

        Assert.True((await LatestAsync()).GetProperty("hasMoved").GetBoolean());
        Assert.True((await SubmissionAsync(id)).GetProperty("hasMoved").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync(id, isApproved: true));

        Assert.True(await HasMovedAsync());
    }

    private static Guid Id(JsonElement verification) => verification.GetProperty("id").GetGuid();

    private static bool IsAboutVerification(JsonElement alert) => alert.GetProperty("kind").GetString()!.StartsWith("Verification");

    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(20, 10);
        using SKData picture = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return picture.ToArray();
    }

    private static async Task<HttpResponseMessage> TrySendAsync(
        HttpClient client, string kind = "Identity", Guid? id = null, string fullName = FullName, byte[][]? photos = null)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(kind), "kind" },
            { new StringContent(fullName), "fullName" }
        };
        foreach (byte[] photo in photos ?? [Picture()])
            form.Add(new ByteArrayContent(photo), "photos", "photo.png");
        return await client.PutAsync($"{Own}/{id ?? Guid.NewGuid()}", form);
    }

    private static Task<HttpStatusCode> SendAsync(HttpClient client, string kind = "Identity", Guid? id = null) =>
        StatusOfAsync(TrySendAsync(client, kind, id));

    private async Task<Guid> SendNewAsync(string kind = "Identity")
    {
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(Alice, kind, id));
        return id;
    }

    private static Task<HttpStatusCode> WithdrawAsync(HttpClient client, Guid id) => StatusOfAsync(client.DeleteAsync($"{Own}/{id}"));

    private Task<HttpResponseMessage> TryDecideAsync(Guid id, bool? isApproved, string? reason, HttpClient? client = null) =>
        (client ?? _administrator).PostAsJsonAsync($"{Queue}/{id}/decision", new { isApproved, reason });

    private Task<HttpStatusCode> DecideAsync(Guid id, bool isApproved, string? reason = null, HttpClient? client = null) =>
        StatusOfAsync(TryDecideAsync(id, isApproved, reason, client));

    private async Task<JsonElement[]> QueueAsync() =>
        [.. (await _administrator.GetFromJsonAsync<JsonElement>(Queue)).GetProperty("waiting").EnumerateArray()];

    private Task<JsonElement> SubmissionAsync(Guid id) => _administrator.GetFromJsonAsync<JsonElement>($"{Queue}/{id}");

    private Task<byte[]> PictureAsync(Guid id, Guid picture) => _administrator.GetByteArrayAsync($"{Queue}/{id}/pictures/{picture}");

    private async Task<JsonElement> LatestAsync() => (await Alice.GetFromJsonAsync<JsonElement>(Own)).GetProperty("latest");

    private async Task<Guid> MemberIdAsync() =>
        (await OpenVisitor().GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}")).GetProperty("memberId").GetGuid();

    /// <returns>Alice's profile, as Bob sees it.</returns>
    private async Task<JsonElement> ProfileAsync() => await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{await MemberIdAsync()}");

    private async Task<bool> HasMovedAsync() =>
        (await ProfileAsync()).GetProperty("verification").GetProperty("hasMoved").GetBoolean();

    private Task<int> CountPicturesAsync() => WithAsync<MembersDbContext, int>(db => db.EvidencePictures.CountAsync());

    private Task<List<EvidenceView>> ViewsAsync() =>
        WithAsync<MembersDbContext, List<EvidenceView>>(db => db.EvidenceViews.AsNoTracking().ToListAsync());
}
