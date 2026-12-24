using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Moderation.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers reporting listings, members and conversations, and what moderators do about it.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ModerationTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string Queue = "/api/v1/moderation/cases";

    private HttpClient _moderator = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _moderator = SignInAs("mod", "Moderator");
    }

    [Fact]
    public async Task Should_GroupReportsAboutTheSameThing_When_SeveralMembersReportIt()
    {
        Guid sent = Guid.NewGuid();
        Guid first = await ReportAsync(Bob, id: sent);
        Assert.Equal(first, await ReportAsync(Bob, id: sent)); // the same form, sent twice
        Assert.Equal(first, await ReportAsync(Carol, reason: "Dishonest"));
        Assert.Equal(HttpStatusCode.Conflict, await TryReportAsync(Carol, id: sent));
        Guid other = await ReportAsync(Bob, "Member", await MemberIdAsync(Carol));

        JsonElement[] cases = await CasesAsync();

        Assert.Equal([first, other], cases.Select(Id));
        Assert.Equal(["Bobby", "Caz"], cases[0].GetProperty("reports").EnumerateArray().Select(report => report.GetProperty("reporterName").GetString()));
        Assert.Equal("Ladder", cases[0].GetProperty("title").GetString());
        Assert.Equal("Ally", cases[0].GetProperty("memberName").GetString());
        Assert.Equal("Caz", cases[1].GetProperty("memberName").GetString());
    }

    [Fact]
    public async Task Should_OpenOneCase_When_ReportsArriveTogether()
    {
        Guid twice = Guid.NewGuid();
        Guid[] cases = await Task.WhenAll(
            ReportAsync(Bob, id: twice), ReportAsync(Bob, id: twice), ReportAsync(Carol), ReportAsync(Bob), ReportAsync(Carol));

        Assert.Single(cases.Distinct());
        Assert.Equal(4, Assert.Single(await CasesAsync()).GetProperty("reports").GetArrayLength());
    }

    [Fact]
    public async Task Should_ListTheMostSevereFirst_And_LetAModeratorRankThem()
    {
        Guid normal = await ReportAsync(Bob, "Member", await MemberIdAsync(Alice), "Dishonest");
        Guid later = await ReportAsync(Bob, "Member", await MemberIdAsync(Carol), "Other");
        Guid unsafeListing = await ReportAsync(Bob);
        Assert.Equal([unsafeListing, normal, later], (await CasesAsync()).Select(Id));

        Assert.Equal(HttpStatusCode.NoContent, await RankAsync(later, "Urgent"));
        Assert.Equal(HttpStatusCode.NoContent, await RankAsync(unsafeListing, "Low"));
        await ReportAsync(Carol); // doesn't undo the moderator's choice
        Assert.Equal([later, normal, unsafeListing], (await CasesAsync()).Select(Id));
        Assert.Equal(HttpStatusCode.BadRequest, await RankAsync(later, null));

        JsonElement step = Assert.Single((await CaseAsync(later)).GetProperty("events").EnumerateArray());
        Assert.Equal(("Ranked", "Urgent", "mod"), (
            step.GetProperty("kind").GetString(), step.GetProperty("detail").GetString(), step.GetProperty("accountId").GetString()));
    }

    [Fact]
    public async Task Should_RecordEachReadingForGood_When_AModeratorOpensAConversation()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await WriteAsync(Alice, "Pay me first");
        await ProposeAsync(Bob, "Eggs");
        Guid id = await ReportAsync(Bob, "Conversation", RequestId);

        JsonElement about = (await CaseAsync(id)).GetProperty("case");
        Assert.Equal("Ally", about.GetProperty("memberName").GetString());
        Assert.Equal(0, await CountReadingsAsync());

        JsonElement[] messages = await ReadConversationAsync(id);
        await ReadConversationAsync(id);

        Assert.Equal(["Ally", "Bobby"], messages.Select(message => message.GetProperty("authorName").GetString()));
        Assert.Equal("Pay me first", messages[0].GetProperty("text").GetString());
        Assert.Equal("Eggs", messages[1].GetProperty("inReturn").GetString());
        Assert.Equal(2, await CountReadingsAsync());
        Assert.Equal(
            ["ConversationRead", "ConversationRead"],
            (await CaseAsync(id)).GetProperty("events").EnumerateArray().Select(step => step.GetProperty("kind").GetString()));

        foreach (string change in new[] { "DELETE FROM moderation.ConversationAccesses", "UPDATE moderation.ConversationAccesses SET AccountId = 'x'" })
        {
            SqlException error = await Assert.ThrowsAsync<SqlException>(
                () => WithAsync<ModerationDbContext, int>(db => db.Database.ExecuteSqlRawAsync(change)));
            Assert.Equal(51000, error.Number);
        }

        Assert.Equal(HttpStatusCode.NoContent, await CloseCaseAsync(id, "Warned", "Don't ask for money."));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(_moderator.PostAsync($"{Queue}/{id}/conversation", null)));
        Assert.Equal(2, await CountReadingsAsync());
    }

    [Fact]
    public async Task Should_KeepOtherConversationsClosedToModerators()
    {
        Guid id = await ReportAsync(Bob);

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(_moderator.PostAsync($"{Queue}/{id}/conversation", null)));
        Assert.Equal(0, await CountReadingsAsync());
    }

    [Theory]
    [InlineData("Dismissed", "ReportDismissed", "Dismissed")]
    [InlineData("Escalated", "ReportUpheld", "Upheld")]
    [InlineData("Warned", "ReportUpheld", "Upheld")]
    public async Task Should_TellEachReporterOnce_When_AModeratorDecides(string outcome, string alert, string progress)
    {
        Guid id = await ReportAsync(Bob);
        await ReportAsync(Bob);
        await ReportAsync(Carol);
        Assert.Equal("Waiting", (await OwnCaseAsync(Bob, id)).GetProperty("progress").GetString());

        Assert.Equal(HttpStatusCode.NoContent, await CloseCaseAsync(id, outcome, "Take care.", reportCount: 3));

        foreach (HttpClient reporter in new[] { Bob, Carol })
        {
            Assert.Equal((alert, id, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(reporter))));
            JsonElement seen = await OwnCaseAsync(reporter, id);
            Assert.Equal(progress, seen.GetProperty("progress").GetString());
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("note").ValueKind);
        }

        Assert.Equal(2, (await OwnCaseAsync(Bob, id)).GetProperty("reports").GetArrayLength());
        Assert.Equal(outcome == "Warned" ? 1 : 0, (await AlertsAsync(Alice)).Length);
        Assert.True(await IsOfferedAsync());
        Assert.Empty(await CasesAsync());
        Assert.Equal([id], (await CasesAsync("?closed=true")).Select(Id));
    }

    [Fact]
    public async Task Should_TellAWarnedMemberWhy_ButNotWhoReportedThem()
    {
        Guid id = await ReportAsync(Bob, "Member", await MemberIdAsync(Alice));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.GetAsync($"/api/v1/reports/cases/{id}")));

        await CloseCaseAsync(id, "Warned", " Be kind. ");

        Assert.Equal(("WarningReceived", id, "", null), Read(Assert.Single(await AlertsAsync(Alice))));
        JsonElement seen = await OwnCaseAsync(Alice, id);
        Assert.Equal("Be kind.", seen.GetProperty("note").GetString());
        Assert.Equal("Warned", seen.GetProperty("progress").GetString());
        Assert.True(seen.GetProperty("isAboutYou").GetBoolean());
        Assert.DoesNotContain("Bob", seen.GetRawText());
        Assert.DoesNotContain("It wobbles", seen.GetRawText());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.GetAsync($"/api/v1/reports/cases/{id}")));

        Guid next = await ReportAsync(Bob);
        Assert.NotEqual(id, next);
        Assert.Equal(1, (await CaseAsync(next)).GetProperty("earlierCases").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_RemoveTheListingAndEndWhatDependedOnIt_When_AModeratorDecides(bool isAgreed)
    {
        await AskAsync(Bob);
        if (isAgreed)
        {
            await AnswerAsync(Alice, accept: true);
            await AgreeOnAsync("Eggs");
        }

        Guid id = await ReportAsync(Carol);
        Assert.Equal(HttpStatusCode.NoContent, await CloseCaseAsync(id, "ListingRemoved", "It is unsafe."));

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.Equal(("OwnListingTakenDown", id, "Ladder", null), Read((await AlertsAsync(Alice))[0]));
        Assert.Equal(("ReportUpheld", id, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Carol))));
        Assert.Equal(("ListingTakenDown", RequestId, "Ladder", null), Read((await AlertsAsync(Bob))[0]));
        Assert.Equal("ListingRemoved", (await OwnCaseAsync(Carol, id)).GetProperty("progress").GetString());
        if (isAgreed)
        {
            JsonElement exchange = await ExchangeAsync(Bob);
            Assert.Equal("Cancelled", exchange.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, exchange.GetProperty("closedByYou").ValueKind);
        }
        else
        {
            Assert.NotEqual("Open", await StatusAsync());
        }

        JsonElement kept = await CaseAsync(id);
        Assert.Equal("Six metres", kept.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Should_LetALoanGoOn_When_ItsListingIsRemoved()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await HandOverAsync();
        Guid id = await ReportAsync(Carol);

        Assert.Equal(HttpStatusCode.NoContent, await CloseCaseAsync(id, "ListingRemoved", "It is unsafe."));

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));
        Assert.Equal("Completed", await ExchangeStatusAsync());
    }

    [Fact]
    public async Task Should_AskTheModeratorToLookAgain_When_AnotherReportArrivedOrItWasDecided()
    {
        Guid id = await ReportAsync(Bob);
        await ReportAsync(Carol);

        Assert.Equal(HttpStatusCode.Conflict, await CloseCaseAsync(id, "Dismissed", null));
        HttpStatusCode[] answers = await Task.WhenAll(
            CloseCaseAsync(id, "Dismissed", null, reportCount: 2), CloseCaseAsync(id, "Warned", "Careful.", reportCount: 2));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Order());
        Assert.Single(await AlertsAsync(Bob));
        Assert.Equal(HttpStatusCode.Conflict, await RankAsync(id, "Low"));
    }

    [Fact]
    public async Task Should_KeepModeratorsOutOfCasesTheyArePartOf()
    {
        HttpClient alice = SignInAs("alice", "Moderator");
        HttpClient bob = SignInAs("bob", "SysAdmin");
        HttpClient carol = SignInAs("carol", "SysAdmin");
        Guid id = await ReportAsync(Bob);

        foreach (HttpClient involved in new[] { alice, bob })
        {
            Assert.Empty((await involved.GetFromJsonAsync<JsonElement>(Queue)).GetProperty("cases").EnumerateArray());
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(involved.GetAsync($"{Queue}/{id}")));
            Assert.Equal(HttpStatusCode.Forbidden, await CloseCaseAsync(id, "Dismissed", null, client: involved));
        }

        Assert.Equal(HttpStatusCode.NoContent, await CloseCaseAsync(id, "Dismissed", null, client: carol));
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/{0}")]
    [InlineData("PUT", "/{0}/severity")]
    [InlineData("POST", "/{0}/conversation")]
    [InlineData("POST", "/{0}/closing")]
    public async Task Should_RefuseAnyoneWhoIsNotAModerator(string method, string path)
    {
        Guid id = await ReportAsync(Bob);
        foreach (HttpClient client in new[] { Carol, SignInAs("dave", "Editor") })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), Queue + string.Format(path, id));
            if (method != "GET")
                request.Content = JsonContent.Create(new { severity = "Low", outcome = "Dismissed", reportCount = 1 });
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.SendAsync(request)));
        }

        Assert.Single(await CasesAsync());
    }

    [Fact]
    public async Task Should_RefuseReportsThatMakeNoSense()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);

        Assert.Equal(HttpStatusCode.Conflict, await TryReportAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await TryReportAsync(Bob, "Member", await MemberIdAsync(Bob)));
        Assert.Equal(HttpStatusCode.Forbidden, await TryReportAsync(Carol, "Conversation", RequestId));
        Assert.Equal(HttpStatusCode.Forbidden, await TryReportAsync(_moderator)); // has no profile
        foreach (string type in new[] { "Listing", "Member", "Conversation" })
            Assert.Equal(HttpStatusCode.NotFound, await TryReportAsync(Bob, type, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Unauthorized, await TryReportAsync(OpenVisitor()));
        Assert.Empty(await CasesAsync());
    }

    [Fact]
    public async Task Should_SayWhatIsMissing_When_AReportOrDecisionIsIncomplete()
    {
        Assert.Equal(["details", "reason", "subjectType"], await ErrorsAsync(
            Bob.PutAsJsonAsync($"/api/v1/reports/{Guid.NewGuid()}", new { subjectId = ListingId, details = " " })));
        Assert.Equal(["details"], await ErrorsAsync(SendAsync(Bob, details: new string('x', 1001))));

        Guid listing = await ReportAsync(Bob);
        Guid member = await ReportAsync(Bob, "Member", await MemberIdAsync(Alice));
        Assert.Equal(["note", "outcome"], await ErrorsAsync(DecideAsync(listing, null, null)));
        Assert.Equal(["note"], await ErrorsAsync(DecideAsync(listing, "ListingRemoved", " ")));
        Assert.Equal(["note"], await ErrorsAsync(DecideAsync(listing, "Dismissed", new string('x', 1001))));
        Assert.Equal(["outcome"], await ErrorsAsync(DecideAsync(member, "ListingRemoved", "Why")));
        Assert.Equal(["page"], await ErrorsAsync(_moderator.GetAsync(Queue + "?page=0")));
        Assert.Equal(2, (await CasesAsync()).Length);
    }

    [Fact]
    public async Task Should_ForgetACaseAfterSixYears_ButNotWhoReadAConversation()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        Guid open = await ReportAsync(Bob);
        Guid closed = await ReportAsync(Bob, "Conversation", RequestId);
        await ReadConversationAsync(closed);
        await CloseCaseAsync(closed, "Dismissed", null);

        Clock.Advance(TimeSpan.FromDays(6 * 365));
        await Task.Delay(1000);
        Assert.Single(await CasesAsync("?closed=true"));

        Clock.Advance(TimeSpan.FromDays(3));
        await WaitForAsync(async () => (await CasesAsync("?closed=true")).Length == 0);
        Assert.Equal([open], (await CasesAsync()).Select(Id));
        Assert.Equal(1, await WithAsync<ModerationDbContext, int>(db => db.Reports.CountAsync()));
        Assert.Equal(1, await CountReadingsAsync());
    }

    [Fact]
    public async Task Should_FinishARemovalLater_When_ItWasInterrupted()
    {
        await AskAsync(Bob);
        Guid id = await ReportAsync(Carol);
        await CloseCaseAsync(id, "Dismissed", null);
        await WithAsync<ModerationDbContext, int>(
            db => db.Cases.ExecuteUpdateAsync(update => update.SetProperty(moderated => moderated.MustRemoveListing, true)));

        await WaitForAsync(async () => !await WithAsync<ModerationDbContext, bool>(
            db => db.Cases.AnyAsync(moderated => moderated.MustRemoveListing)));

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        await WaitForAsync(async () => (await AlertsAsync(Bob)).Length == 1);
        Assert.Equal("ListingTakenDown", (await AlertsAsync(Bob))[0].GetProperty("kind").GetString());
    }

    private static Guid Id(JsonElement moderated) => moderated.GetProperty("id").GetGuid();

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        // Answers with the profile that they already have.
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ignored" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> SendAsync(
        HttpClient client, string type = "Listing", Guid? subject = null, string reason = "Unsafe", Guid? id = null,
        string details = " It wobbles ") =>
        client.PutAsJsonAsync(
            $"/api/v1/reports/{id ?? Guid.NewGuid()}",
            new { subjectType = type, subjectId = subject ?? ListingId, reason, details });

    private async Task<HttpStatusCode> TryReportAsync(HttpClient client, string type = "Listing", Guid? subject = null, Guid? id = null) =>
        await StatusOfAsync(SendAsync(client, type, subject, id: id));

    /// <returns>The case.</returns>
    private async Task<Guid> ReportAsync(
        HttpClient client, string type = "Listing", Guid? subject = null, string reason = "Unsafe", Guid? id = null)
    {
        using HttpResponseMessage response = await SendAsync(client, type, subject, reason, id);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caseId").GetGuid();
    }

    private async Task<JsonElement[]> CasesAsync(string query = "") =>
        [.. (await _moderator.GetFromJsonAsync<JsonElement>(Queue + query)).GetProperty("cases").EnumerateArray()];

    private Task<JsonElement> CaseAsync(Guid id) => _moderator.GetFromJsonAsync<JsonElement>($"{Queue}/{id}");

    private static Task<JsonElement> OwnCaseAsync(HttpClient client, Guid id) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/reports/cases/{id}");

    private Task<HttpStatusCode> RankAsync(Guid id, string? severity) =>
        StatusOfAsync(_moderator.PutAsJsonAsync($"{Queue}/{id}/severity", new { severity }));

    private async Task<JsonElement[]> ReadConversationAsync(Guid id)
    {
        using HttpResponseMessage response = await _moderator.PostAsync($"{Queue}/{id}/conversation", null);
        response.EnsureSuccessStatusCode();
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()];
    }

    private Task<int> CountReadingsAsync() =>
        WithAsync<ModerationDbContext, int>(db => db.ConversationAccesses.CountAsync(read => read.AccountId == "mod"));

    private Task<HttpResponseMessage> DecideAsync(
        Guid id, string? outcome, string? note, int reportCount = 1, HttpClient? client = null) =>
        (client ?? _moderator).PostAsJsonAsync($"{Queue}/{id}/closing", new { outcome, note, reportCount });

    private Task<HttpStatusCode> CloseCaseAsync(
        Guid id, string? outcome, string? note, int reportCount = 1, HttpClient? client = null) =>
        StatusOfAsync(DecideAsync(id, outcome, note, reportCount, client));

    /// <returns>The fields that were wrong.</returns>
    private static async Task<string[]> ErrorsAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        return [.. errors.EnumerateObject().Select(error => error.Name).Order()];
    }
}
