using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Moderation.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice and Bob can't settle a claim about her ladder, so a moderator decides.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ClaimDecisionTests(SqlServerFixture sqlServer) : BorrowedLadderTests(sqlServer)
{
    private HttpClient _moderator = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await HandOverAsync();
        _moderator = SignInAs("mod", "Moderator");
    }

    [Fact]
    public async Task Should_ShowTheModeratorEverything_And_RecordWhoReadsTheConversation()
    {
        await WriteAsync(Bob, "Is it at the shed?");
        await RaiseAsync(photos: [Photo()]);
        JsonElement listed = Assert.Single(await QueueAsync());
        Assert.Equal((ClaimId, "Ally", "Bobby", "Waiting"), (
            listed.GetProperty("id").GetGuid(), listed.GetProperty("ownerName").GetString(),
            listed.GetProperty("borrowerName").GetString(), StatusOf(listed)));
        await DisputeAsync(Bob);

        JsonElement seen = await CaseAsync();

        Assert.Equal("Mend it", seen.GetProperty("wanted").GetString());
        Assert.Equal(
            [("Owner", "A rung broke"), ("Borrower", "It was cracked before")],
            seen.GetProperty("statements").EnumerateArray().Select(said => (said.GetProperty("by").GetString()!, said.GetProperty("text").GetString()!)));
        JsonElement loan = seen.GetProperty("loan");
        Assert.Equal(("Eggs", "2026-07-10", "2026-07-10", "OnLoan"), (
            loan.GetProperty("inReturn").GetString(), loan.GetProperty("returnBy").GetString(), loan.GetProperty("dueOn").GetString(),
            StatusOf(loan)));
        Assert.Equal(JsonValueKind.String, loan.GetProperty("handedOverAtUtc").ValueKind);
        string photo = $"/api/v1/moderation/claims/{ClaimId}/photos/{seen.GetProperty("statements")[0].GetProperty("photoIds")[0].GetGuid()}";
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(_moderator.GetAsync(photo)));

        Assert.Empty(seen.GetProperty("readings").EnumerateArray());
        using HttpResponseMessage opened = await _moderator.PostAsync($"/api/v1/moderation/claims/{ClaimId}/conversation", null);
        Assert.Contains("Is it at the shed?", await opened.Content.ReadAsStringAsync());
        Assert.Equal("mod", Assert.Single((await CaseAsync()).GetProperty("readings").EnumerateArray()).GetProperty("accountId").GetString());
        Assert.Equal((RequestId, ClaimId), await WithAsync<ModerationDbContext, (Guid, Guid)>(async db =>
        {
            ConversationAccess access = await db.ConversationAccesses.AsNoTracking().SingleAsync();
            return (access.ConversationId, access.CaseId);
        }));
    }

    [Theory]
    [InlineData("BorrowerResponsible")]
    [InlineData("OwnerAtFault")]
    [InlineData("Nobody")]
    public async Task Should_TellBothAndOnlyMarkWhoeverIsAtFault(string decision)
    {
        await ReturnAsync(Alice);
        await RaiseAsync();
        await DisputeAsync(Bob);

        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync(decision));

        foreach (HttpClient client in new[] { Alice, Bob })
        {
            Assert.Contains(("ClaimDecided", ClaimId, "Ladder", null), (await AlertsAsync(client)).Select(Read));
            Assert.Empty(await AlertsAsync(client, "urgent"));
            JsonElement claim = await ClaimAsync(client);
            Assert.Equal(("Decided", decision, "The crack is old"), (
                StatusOf(claim), claim.GetProperty("decision").GetString(), claim.GetProperty("reason").GetString()));
            Assert.Contains("@", claim.GetProperty("contactEmail").GetString());
            Assert.DoesNotContain("\"mod\"", claim.GetRawText());
            JsonElement recorded = Assert.Single((await ExchangeAsync(client)).GetProperty("claims").EnumerateArray());
            Assert.Equal(decision, recorded.GetProperty("decision").GetString());
            Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(client, "It is settled now"));
        }

        Assert.Equal("mod", (await CaseAsync()).GetProperty("decidedBy").GetString());
        Guid bob = await IdOfOtherAsync(Alice), alice = await IdOfOtherAsync(Bob);
        Assert.Equal(decision == "BorrowerResponsible" ? 1 : 0, await CountDisputesAsync(bob));
        Assert.Equal(decision == "OwnerAtFault" ? 1 : 0, await CountDisputesAsync(alice));
        Assert.Empty(await QueueAsync());
        Assert.Single(await QueueAsync(closed: true));
        // What was decided stays so.
        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync("Nobody"));
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(Bob, await WantedIdAsync()));
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Alice));
        Assert.Equal(HttpStatusCode.Conflict, await RaiseAsync(id: Guid.NewGuid()));

        Clock.Advance(TimeSpan.FromDays((2 * 365) - 2));
        Assert.Equal(decision == "Nobody" ? 0 : 1, await CountDisputesAsync(bob) + await CountDisputesAsync(alice));
        Clock.Advance(TimeSpan.FromDays(4));
        Assert.Equal(0, await CountDisputesAsync(bob) + await CountDisputesAsync(alice));
    }

    [Fact]
    public async Task Should_WaitSevenDaysForTheBorrower_When_TheySayNothing()
    {
        await RaiseAsync();
        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync());
        Assert.Equal(HttpStatusCode.Conflict, await AskMemberAsync("Owner"));

        Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync());
        Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync("BorrowerResponsible"));
        Assert.Empty(await UrgentKindsAsync());
        Assert.True((await ExchangeAsync(Alice)).GetProperty("canGiveUp").GetBoolean());
    }

    [Fact]
    public async Task Should_AttachAnswers_And_WaitForThemBeforeDeciding()
    {
        await RaiseAsync();
        await DisputeAsync(Bob);
        Guid toAlice = Guid.NewGuid(), toBob = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await AskMemberAsync("Owner", toAlice));
        Assert.Equal(HttpStatusCode.NoContent, await AskMemberAsync("Owner", toAlice)); // a second click
        Assert.Equal(HttpStatusCode.Conflict, await AskMemberAsync("Owner")); // still owes an answer
        Assert.Equal(HttpStatusCode.NoContent, await AskMemberAsync("Borrower", toBob));
        foreach (HttpClient client in new[] { Alice, Bob })
        {
            Assert.Equal(("ClaimQuestion", ClaimId, "Ladder", null), Read(Assert.Single(await AlertsAsync(client, "urgent"))));
            Assert.Equal(2, (await ClaimAsync(client)).GetProperty("questions").GetArrayLength());
        }

        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerQuestionAsync(Bob, toAlice));
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerQuestionAsync(Carol, toAlice));
        Assert.Equal(HttpStatusCode.NotFound, await AnswerQuestionAsync(Alice, Guid.NewGuid()));
        Assert.Equal(["answer"], await ErrorsAsync(TryAnswerAsync(Alice, toAlice, " ")));
        Assert.Equal(HttpStatusCode.NoContent, await AnswerQuestionAsync(Alice, toAlice));
        Assert.Equal(HttpStatusCode.NoContent, await AnswerQuestionAsync(Alice, toAlice));

        Assert.Empty(await AlertsAsync(Alice, "urgent"));
        Assert.Single(await AlertsAsync(Bob, "urgent"));
        JsonElement question = (await CaseAsync()).GetProperty("questions")[0];
        Assert.Equal(("Owner", "Last May"), (
            question.GetProperty("of").GetString(), question.GetProperty("answer").GetProperty("text").GetString()));
        Assert.False((await ClaimAsync(Bob)).GetProperty("questions")[0].GetProperty("answer").GetProperty("isYours").GetBoolean());

        // Bob stays silent.
        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync());
        Clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync());
        Assert.Empty(await UrgentKindsAsync());
        Assert.Equal(HttpStatusCode.Conflict, await AnswerQuestionAsync(Bob, toBob));
    }

    [Fact]
    public async Task Should_KeepTheBorrowersAlert_Until_TheyAnswerBothTheClaimAndTheQuestion()
    {
        await RaiseAsync();
        Clock.Advance(TimeSpan.FromDays(7));
        var question = Guid.NewGuid();
        await AskMemberAsync("Borrower", question);
        Assert.Equal(["ClaimQuestion", "ClaimRaised"], await UrgentKindsAsync());

        await DisputeAsync(Bob);
        Assert.NotEmpty(await UrgentKindsAsync());
        await AnswerQuestionAsync(Bob, question);
        Assert.Empty(await UrgentKindsAsync());
    }

    /// <summary>What Bob should do about the claim. The loan has alerts of its own.</summary>
    private async Task<string[]> UrgentKindsAsync() =>
    [
        .. (await AlertsAsync(Bob, "urgent")).Select(alert => alert.GetProperty("kind").GetString()!)
            .Where(kind => kind.StartsWith("Claim", StringComparison.Ordinal)).Order()
    ];

    [Fact]
    public async Task Should_NotDecideOnWhatTheModeratorHasNotSeen()
    {
        await RaiseAsync();
        await DisputeAsync(Bob);
        int before = (await CaseAsync()).GetProperty("steps").GetInt32();
        await AskForAsync(Alice, "Only say sorry");

        Assert.Equal(HttpStatusCode.Conflict, await DecideAsync(steps: before));
        Assert.Equal("Disputed", StatusOf(await ClaimAsync(Bob)));
        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync());
    }

    [Fact]
    public async Task Should_LetOnlyOneCount_When_TheBorrowerAcceptsAtTheSameMoment()
    {
        await RaiseAsync();
        await DisputeAsync(Bob);
        Guid wanted = await WantedIdAsync();
        int steps = (await CaseAsync()).GetProperty("steps").GetInt32();

        Task<HttpStatusCode> accepting = AcceptAsync(Bob, wanted), deciding = DecideAsync(steps: steps);
        await Task.WhenAll(accepting, deciding);

        Assert.Contains((await accepting, await deciding, StatusOf(await ClaimAsync(Bob))), new[]
        {
            (HttpStatusCode.NoContent, HttpStatusCode.Conflict, "Settled"), (HttpStatusCode.Conflict, HttpStatusCode.NoContent, "Decided")
        });
    }

    [Fact]
    public async Task Should_StillCount_When_AReminderIsSentAtTheSameMoment()
    {
        await RaiseAsync();
        await DisputeAsync(Bob);
        int steps = (await CaseAsync()).GetProperty("steps").GetInt32();
        Assert.Equal(HttpStatusCode.NoContent, await WhileAReminderIsSavedAsync(() => DecideAsync(steps: steps)));
        Assert.Equal(HttpStatusCode.NoContent, await WhileAReminderIsSavedAsync(() => RaiseAsync("Lost", id: Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.NoContent, await WhileAReminderIsSavedAsync(() => WriteAsync(Bob, "I am sorry")));
        Assert.Equal(HttpStatusCode.NoContent, await WhileAReminderIsSavedAsync(() => ReturnAsync(Alice)));
    }

    /// <summary>Makes a change that has read the exchange, but can't save before something else has changed it.</summary>
    private Task<HttpStatusCode> WhileAReminderIsSavedAsync(Func<Task<HttpStatusCode>> change) =>
        WithAsync<ExchangesDbContext, HttpStatusCode>(db => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using IDbContextTransaction reminder = await db.Database.BeginTransactionAsync();
            await db.Exchanges.ExecuteUpdateAsync(set => set.SetProperty(exchange => exchange.RemindOn, exchange => exchange.RemindOn));
            Task<HttpStatusCode> changing = change();
            await using (AsyncServiceScope other = Services.CreateAsyncScope())
            {
                ExchangesDbContext watcher = other.ServiceProvider.GetRequiredService<ExchangesDbContext>();
                for (int i = 0; i < 200 && !await IsWaitingAsync(watcher); i++)
                    await Task.Delay(50);
                Assert.True(await IsWaitingAsync(watcher));
            }

            await reminder.CommitAsync();
            return await changing;
        }));

    private static async Task<bool> IsWaitingAsync(DbContext db) =>
        await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID()").SingleAsync() > 0;

    [Fact]
    public async Task Should_KeepOutEveryoneButAModeratorWhoIsNotPartOfIt()
    {
        await RaiseAsync(photos: [Photo()]);
        await DisputeAsync(Bob);
        Guid photo = (await CaseAsync()).GetProperty("statements")[0].GetProperty("photoIds")[0].GetGuid();
        HttpClient moderatingBob = SignInAs("bob", "Moderator");
        Assert.Empty(await QueueAsync(moderatingBob));

        foreach (HttpClient client in new[] { Alice, Carol, moderatingBob })
        {
            foreach (string path in new[] { "", $"/photos/{photo}" })
                Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.GetAsync($"/api/v1/moderation/claims/{ClaimId}{path}")));
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.PostAsync($"/api/v1/moderation/claims/{ClaimId}/conversation", null)));
            Assert.Equal(HttpStatusCode.Forbidden, await AskMemberAsync("Owner", client: client));
            Assert.Equal(HttpStatusCode.Forbidden, await DecideAsync(client: client, steps: 1));
        }

        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.GetAsync("/api/v1/moderation/claims")));
        Assert.Equal(0, await WithAsync<ModerationDbContext, int>(db => db.ConversationAccesses.CountAsync()));
        Assert.Equal("Disputed", StatusOf(await ClaimAsync(Alice)));
    }

    [Fact]
    public async Task Should_SayWhatToCorrect()
    {
        await RaiseAsync();
        await DisputeAsync(Bob);
        Assert.Equal(["decision", "reason"], await ErrorsAsync(_moderator.PostAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/decision", new { reason = " ", steps = 1 })));
        Assert.Equal(["of", "text"], await ErrorsAsync(_moderator.PutAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/questions/{Guid.NewGuid()}", new { text = new string('x', 1001) })));
    }

    [Fact]
    public async Task Should_LetASuspendedMemberAnswer()
    {
        await RaiseAsync();
        await DisputeAsync(Bob);
        var question = Guid.NewGuid();
        await AskMemberAsync("Borrower", question);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(SignInAs("root", "SysAdmin").PutAsJsonAsync(
            $"/api/v1/suspensions/{Guid.NewGuid()}", new { memberId = await IdOfOtherAsync(Alice), reason = "You sold a drill" })));
        Assert.Equal(HttpStatusCode.NoContent, await AnswerQuestionAsync(Bob, question));
    }

    private async Task<JsonElement[]> QueueAsync(HttpClient? client = null, bool closed = false) =>
    [
        .. (await (client ?? _moderator).GetFromJsonAsync<JsonElement>($"/api/v1/moderation/claims?closed={closed}"))
            .GetProperty("claims").EnumerateArray()
    ];

    private async Task<JsonElement> CaseAsync() => await _moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/claims/{ClaimId}");

    private Task<HttpStatusCode> AskMemberAsync(string of, Guid? id = null, HttpClient? client = null) =>
        StatusOfAsync((client ?? _moderator).PutAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/questions/{id ?? Guid.NewGuid()}", new { of, text = "When was it cracked?" }));

    private Task<HttpResponseMessage> TryAnswerAsync(HttpClient client, Guid question, string answer) =>
        client.PutAsJsonAsync($"/api/v1/claims/{ClaimId}/answers/{question}", new { answer });

    private Task<HttpStatusCode> AnswerQuestionAsync(HttpClient client, Guid question) =>
        StatusOfAsync(TryAnswerAsync(client, question, " Last May "));

    /// <param name="decision">What is decided.</param>
    /// <param name="steps">How much had happened when the moderator looked. As it is now, unless it is given.</param>
    /// <param name="client">Who decides.</param>
    private async Task<HttpStatusCode> DecideAsync(string decision = "Nobody", int? steps = null, HttpClient? client = null)
    {
        steps ??= (await CaseAsync()).GetProperty("steps").GetInt32();
        return await StatusOfAsync((client ?? _moderator).PostAsJsonAsync(
            $"/api/v1/moderation/claims/{ClaimId}/decision", new { decision, reason = " The crack is old ", steps }));
    }

    private async Task<Guid> IdOfOtherAsync(HttpClient client) => (await RequestAsync(client)).GetProperty("memberId").GetGuid();

    private async Task<int> CountDisputesAsync(Guid memberId)
    {
        JsonElement disputes = (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{memberId}/reviews")).GetProperty("disputes");
        return disputes.ValueKind == JsonValueKind.Null ? 0 : disputes.GetProperty("count").GetInt32();
    }
}
