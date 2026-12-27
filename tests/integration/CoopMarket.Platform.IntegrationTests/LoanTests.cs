using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice's ladder goes to Bob, who has to bring it back.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class LoanTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
    }

    [Fact]
    public async Task Should_StartTheLoan_When_BothHaveConfirmed()
    {
        Guid terms = await AgreeOnAsync("Eggs");
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms)); // she can't confirm for him

        Assert.Equal(("Agreed", true, false), Handover(await ExchangeAsync(Alice)));
        Assert.Equal(("Agreed", false, true), Handover(await ExchangeAsync(Bob)));
        Assert.Equal(("HandoverConfirmed", RequestId, "Ladder", "Ally"), Read((await AlertsAsync(Bob))[0]));
        Assert.Single(await AlertsAsync(Bob), alert => alert.GetProperty("kind").GetString() == "HandoverConfirmed");
        Assert.Empty(await LoansAsync(Bob));

        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms));

        foreach (HttpClient member in new[] { Alice, Bob })
        {
            JsonElement exchange = await ExchangeAsync(member);
            Assert.Equal(("OnLoan", true, true), Handover(exchange));
            Assert.Equal("2026-07-10", exchange.GetProperty("dueOn").GetString());
            Assert.False(exchange.GetProperty("isOverdue").GetBoolean());
            Assert.Equal("OnLoan", Assert.Single(await RequestsAsync(member)).GetProperty("exchangeStatus").GetString());
        }

        Assert.Equal(("LoanStarted", RequestId, "Ladder", "Bobby"), Read((await AlertsAsync(Alice))[0]));
    }

    [Fact]
    public async Task Should_StartTheLoanOnce_When_BothConfirmTogether()
    {
        Guid terms = await AgreeOnAsync("Eggs");
        HttpStatusCode[] answers = await Task.WhenAll(ConfirmAsync(Alice, terms), ConfirmAsync(Bob, terms));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
        JsonElement[] alerts = [.. await AlertsAsync(Alice), .. await AlertsAsync(Bob)];
        Assert.Single(alerts, alert => alert.GetProperty("kind").GetString() == "LoanStarted");
    }

    [Fact]
    public async Task Should_WaitAgain_When_AConfirmationIsTakenBack()
    {
        Guid terms = await AgreeOnAsync("Eggs");
        await ConfirmAsync(Alice, terms);
        Assert.Equal(HttpStatusCode.NoContent, await TakeBackAsync(Alice));
        await ConfirmAsync(Bob, terms);
        Assert.Equal(("Agreed", false, true), Handover(await ExchangeAsync(Alice)));

        await ConfirmAsync(Alice, terms);
        Assert.Equal(HttpStatusCode.Conflict, await TakeBackAsync(Alice));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
    }

    [Fact]
    public async Task Should_ConfirmAgain_When_NewTermsAreAccepted()
    {
        Guid first = await AgreeOnAsync("Eggs");
        await ConfirmAsync(Alice, first);
        Guid second = await AgreeOnAsync("Jam", "2026-07-20");

        Assert.Equal(("Agreed", false, false), Handover(await ExchangeAsync(Bob)));
        // Bob's page still shows the earlier terms, so his click can't confirm these.
        Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(Bob, first));
        await ConfirmAsync(Bob, second);
        await ConfirmAsync(Alice, second);
        Assert.Equal("2026-07-20", (await ExchangeAsync(Bob)).GetProperty("dueOn").GetString());
    }

    [Fact]
    public async Task Should_ConfirmOnly_When_TermsAreAgreedAndTheReturnDateIsAhead()
    {
        var proposal = Guid.NewGuid();
        await ProposeAsync(Bob, id: proposal);
        Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(Alice, proposal));
        await AgreeAsync(Alice, proposal);
        await ConfirmAsync(Alice, proposal);
        Assert.True((await ExchangeAsync(Bob)).GetProperty("canConfirm").GetBoolean());

        Clock.Advance(TimeSpan.FromDays(10));

        Assert.False((await ExchangeAsync(Bob)).GetProperty("canConfirm").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(Bob, proposal));
        Assert.Equal("Agreed", await ExchangeStatusAsync());
        Assert.Empty(await LoansAsync(Bob));
    }

    [Fact]
    public async Task Should_RefuseAndRecord_When_SomeoneElseConfirms()
    {
        Guid terms = await AgreeOnAsync("Eggs");
        await ConfirmAsync(Alice, terms);
        Assert.Equal(HttpStatusCode.Forbidden, await ConfirmAsync(Carol, terms));
        Assert.Equal(HttpStatusCode.Forbidden, await TakeBackAsync(Carol));

        Assert.Equal(("Agreed", true, false), Handover(await ExchangeAsync(Alice)));
        string connectionString = await WithAsync<ExchangesDbContext, string>(db => Task.FromResult(db.Database.GetConnectionString()!));
        Assert.Equal(["carol", "carol"], (await RefusalRecords.ReadAsync(connectionString)).Select(refused => refused.AccountId));
        using HttpResponseMessage visitor = await OpenVisitor().GetAsync("/api/v1/loans");
        Assert.Equal(HttpStatusCode.Unauthorized, visitor.StatusCode);
    }

    [Fact]
    public async Task Should_NeverCountBoth_When_ConfirmingAndCancellingCollide()
    {
        Guid terms = await AgreeOnAsync("Eggs");
        await ConfirmAsync(Alice, terms);

        HttpStatusCode[] answers = await Task.WhenAll(ConfirmAsync(Bob, terms), CloseAsync(Alice, "It broke"));

        Assert.Single(answers, answer => answer == HttpStatusCode.NoContent);
        bool isLent = answers[0] == HttpStatusCode.NoContent;
        Assert.Equal(isLent ? "OnLoan" : "Cancelled", await ExchangeStatusAsync());
        Assert.Equal(!isLent, await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_StayOnLoan_When_SomeoneCancelsOrProposesAfterTheHandover()
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.Conflict, await CloseAsync(Bob, "Changed my mind"));
        Assert.Equal(HttpStatusCode.Conflict, await ProposeAsync(Bob, "Nothing"));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, "Is Sunday all right to bring it back?"));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
    }

    [Fact]
    public async Task Should_ListOnlyWhatTheMemberBorrowed_SoonestDueFirst()
    {
        await HandOverAsync("2026-07-20");
        Guid first = RequestId, sooner = await LendAnotherAsync("2026-07-05"), later = await LendAnotherAsync("2026-07-25");

        JsonElement[] loans = await LoansAsync(Bob);
        Assert.Equal([sooner, first, later], loans.Select(loan => loan.GetProperty("id").GetGuid()));
        Assert.Equal(["2026-07-05", "2026-07-20", "2026-07-25"], loans.Select(loan => loan.GetProperty("dueOn").GetString()));
        Assert.All(loans, loan => Assert.Equal("Ally", loan.GetProperty("memberName").GetString()));
        Assert.Empty(await LoansAsync(Alice));
        Assert.Empty(await LoansAsync(Carol));
    }

    [Theory]
    [InlineData("2026-07-10", 7)] // two days before
    [InlineData("2026-07-04", 3)] // on the last day of a short loan
    public async Task Should_RemindTheBorrowerOnce_When_TheLoanIsAboutToEnd(string returnBy, int daysUntil)
    {
        await HandOverAsync(returnBy);
        // To 23:00 in Ireland on the day before.
        Clock.Advance(TimeSpan.FromDays(daysUntil - 1) + TimeSpan.FromHours(10));
        await Task.Delay(500);
        Assert.Empty(await AlertsAsync(Bob, "urgent"));

        Clock.Advance(TimeSpan.FromHours(1));
        JsonElement alert = Assert.Single(await WaitForAlertsAsync(Bob, "urgent"));
        Assert.Equal(("LoanDueSoon", RequestId, "Ladder", null), Read(alert));

        Clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(500);
        // Writing about it doesn't bring it back.
        await WriteAsync(Alice, "See you then.");
        Assert.Single(await AlertsAsync(Bob, "urgent"));
        Assert.DoesNotContain(await AlertsAsync(Alice, "urgent"), _ => true);
    }

    [Fact]
    public async Task Should_TellBothOnceAndBlockNewRequests_When_TheLoanIsOverdue()
    {
        var ownRequest = Guid.NewGuid();
        await HandOverAsync();
        Guid other = await PublishAnotherAsync();
        Assert.Equal(HttpStatusCode.NoContent, await AskForAsync(Bob, other, ownRequest));

        // To 23:59 in Ireland on the due date.
        Clock.Advance(new DateTimeOffset(2026, 7, 10, 22, 59, 0, TimeSpan.Zero) - Clock.GetUtcNow());
        Assert.False(Assert.Single(await LoansAsync(Bob)).GetProperty("isOverdue").GetBoolean());
        Clock.Advance(TimeSpan.FromMinutes(1));

        // It counts from midnight, even before the job has sent the alerts.
        Assert.True(Assert.Single(await LoansAsync(Bob)).GetProperty("isOverdue").GetBoolean());
        Assert.True((await ExchangeAsync(Alice)).GetProperty("isOverdue").GetBoolean());
        Assert.True((await RequestsAsync(Alice)).Single(request => request.GetProperty("id").GetGuid() == RequestId)
            .GetProperty("isOverdue").GetBoolean());
        Guid another = await PublishAnotherAsync();
        Assert.Equal(HttpStatusCode.Conflict, await AskForAsync(Bob, another, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NoContent, await AskForAsync(Carol, another, Guid.NewGuid()));

        await WaitForAsync(async () => (await AlertsAsync(Bob, "urgent")).Any(IsOverdue) && (await AlertsAsync(Alice, "urgent")).Any(IsOverdue));
        Clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(500);
        // It takes the place of the reminder.
        Assert.Equal(("BorrowedOverdue", RequestId, "Ladder", null), Read(Assert.Single(await AlertsAsync(Bob, "urgent"))));
        Assert.Equal(("LentOverdue", RequestId, "Ladder", null), Read(Assert.Single(await AlertsAsync(Alice, "urgent"))));

        static bool IsOverdue(JsonElement alert) => alert.GetProperty("kind").GetString()!.EndsWith("Overdue", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_LetOtherExchangesCarryOn_When_TheBorrowerHasSomethingOverdue()
    {
        await HandOverAsync("2026-07-02");
        var open = Guid.NewGuid();
        await AskForAsync(Bob, await PublishAnotherAsync(), open);
        Clock.Advance(TimeSpan.FromDays(3));

        Assert.True(Assert.Single(await LoansAsync(Bob)).GetProperty("isOverdue").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(Alice, accept: true, id: open));
        var proposal = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await ProposeAsync(Bob, id: proposal, exchange: open));
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, proposal, open));
        // A form that was sent before still counts.
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob));
    }

    [Fact]
    public async Task Should_MarkItInSearchAndTakeNoRequests_When_ItIsOnLoan()
    {
        await AgreeOnAsync("Eggs");
        Assert.Empty(await NearbyAsync());
        JsonElement exchange = await ExchangeAsync(Bob);
        Guid terms = exchange.GetProperty("agreed").GetProperty("id").GetGuid();
        await ConfirmAsync(Alice, terms);
        await ConfirmAsync(Bob, terms);

        JsonElement found = Assert.Single(await NearbyAsync());
        Assert.True(found.GetProperty("isOnLoan").GetBoolean());
        Assert.DoesNotContain("Bobby", found.GetRawText());
        Assert.DoesNotContain("2026-07-10", found.GetRawText());
        Assert.Empty(await NearbyAsync("&availableOnly=true"));

        JsonElement listing = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        Assert.True(listing.GetProperty("isOnLoan").GetBoolean());
        Assert.False(listing.GetProperty("isAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await AskAsync(Carol, id: Guid.NewGuid()));
        await PublishAnotherAsync();
        Assert.Equal(2, (await NearbyAsync()).Length);
        Assert.False(Assert.Single(await NearbyAsync("&availableOnly=true")).GetProperty("isOnLoan").GetBoolean());
    }

    [Fact]
    public async Task Should_LockAvailabilityAndDeletionButNotTheRest_When_ItIsOnLoan()
    {
        await HandOverAsync();
        using HttpResponseMessage hidden =
            await Alice.PutAsJsonAsync($"/api/v1/listings/{ListingId}/availability", new { isAvailable = false });
        using HttpResponseMessage deleted = await Alice.DeleteAsync($"/api/v1/listings/{ListingId}");
        using HttpResponseMessage edited = await SaveListingAsync("/details", "Long ladder", keepPhoto: true);

        Assert.Equal(HttpStatusCode.Conflict, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
        JsonElement found = Assert.Single(await NearbyAsync());
        Assert.Equal("Long ladder", found.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Should_MarkItOnLoan_When_TheApiStoppedBeforeItCould()
    {
        await AgreeOnAsync("Eggs");
        await WithAsync<ExchangesDbContext, int>(async db =>
        {
            Exchange exchange = await db.Exchanges.Include(exchange => exchange.Request).SingleAsync();
            exchange.HandOver(new DateOnly(2026, 7, 10), new DateOnly(2026, 7, 1));
            return await db.SaveChangesAsync();
        });

        Assert.Empty(await NearbyAsync());
        await WaitForAsync(async () => (await NearbyAsync()).Length == 1);
    }

    [Fact]
    public async Task Should_CloseTheLoanAndOfferTheItemAgain_When_TheOwnerHasItBack()
    {
        Assert.Equal(HttpStatusCode.Conflict, await ReturnAsync(Alice)); // it never changed hands
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await ReturnAsync(Bob));
        Assert.Equal(HttpStatusCode.Forbidden, await ReturnAsync(Carol));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent], [await ReturnAsync(Alice), await ReturnAsync(Alice)]);

        JsonElement exchange = await ExchangeAsync(Bob);
        Assert.Equal("Completed", exchange.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, exchange.GetProperty("returnedAtUtc").ValueKind);
        Assert.Single(await AlertsAsync(Bob), alert => alert.GetProperty("kind").GetString() == "ItemReturned");
        Assert.Empty(await LoansAsync(Bob));
        Assert.True(await IsOfferedAsync());
        Assert.False(Assert.Single(await NearbyAsync("&availableOnly=true")).GetProperty("isOnLoan").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Carol, id: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, await ExtendLoanAsync(Alice, "2026-07-20"));
    }

    [Fact]
    public async Task Should_ClearEverythingOverdue_When_TheItemIsBack()
    {
        await HandOverAsync();
        await PublishAnotherAsync();
        await LetItBecomeOverdueAsync();
        await ReturnAsync(Alice);

        Assert.Empty(await AlertsAsync(Alice, "urgent"));
        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Bob, id: Guid.NewGuid()));
    }

    [Fact]
    public async Task Should_StartAgainWithTheNewDate_When_TheOwnerGivesMoreTime()
    {
        await HandOverAsync();
        await LetItBecomeOverdueAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await ExtendLoanAsync(Bob, "2026-07-20"));
        Assert.Equal(HttpStatusCode.NoContent, await ExtendLoanAsync(Alice, "2026-07-20"));
        Assert.Equal(HttpStatusCode.NoContent, await ExtendLoanAsync(Alice, "2026-07-20"));

        JsonElement loan = Assert.Single(await LoansAsync(Bob));
        Assert.Equal(("2026-07-20", false), (loan.GetProperty("dueOn").GetString(), loan.GetProperty("isOverdue").GetBoolean()));
        Assert.Empty(await AlertsAsync(Alice, "urgent"));
        Assert.Empty(await AlertsAsync(Bob, "urgent"));
        Assert.Single(await AlertsAsync(Bob), alert => alert.GetProperty("kind").GetString() == "LoanExtended");
        Guid another = await PublishAnotherAsync();
        Assert.Equal(HttpStatusCode.NoContent, await AskForAsync(Bob, another, Guid.NewGuid()));

        // The reminder and the overdue alert come again.
        Clock.Advance(new DateTimeOffset(2026, 7, 18, 10, 0, 0, TimeSpan.Zero) - Clock.GetUtcNow());
        await WaitForAsync(async () => (await AlertsAsync(Bob, "urgent")).Any(alert => alert.GetProperty("kind").GetString() == "LoanDueSoon"));
        Clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal("LentOverdue", Assert.Single(await WaitForAlertsAsync(Alice, "urgent")).GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("soon")]
    [InlineData("2026-07-09")] // sooner than agreed
    [InlineData("2027-07-02")]
    public async Task Should_SayWhatToCorrect_When_TheNewDateIsWrong(string? dueOn)
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.BadRequest, await ExtendLoanAsync(Alice, dueOn));
        Assert.Equal("2026-07-10", Assert.Single(await LoansAsync(Bob)).GetProperty("dueOn").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_MoveTheDueDate_When_TheOwnerSaysYesToMoreTime(bool isOverdue)
    {
        await HandOverAsync();
        if (isOverdue)
            await LetItBecomeOverdueAsync();
        Assert.Equal(HttpStatusCode.NoContent, await AskForTimeAsync(Bob, "2026-07-20"));
        Assert.Equal(HttpStatusCode.NoContent, await AskForTimeAsync(Bob, "2026-07-20"));

        Assert.Equal(("2026-07-10", "2026-07-20", isOverdue), Asked(await ExchangeAsync(Alice)));
        Assert.Single(await AlertsAsync(Alice), alert => Read(alert) == ("MoreTimeAsked", RequestId, "Ladder", "Bobby"));
        // Asking brings nothing back.
        Assert.Equal(isOverdue ? 1 : 0, (await AlertsAsync(Alice, "urgent")).Length);
        Assert.Equal(isOverdue ? 1 : 0, (await AlertsAsync(Bob, "urgent")).Length);

        Assert.Equal(HttpStatusCode.NoContent, await ExtendLoanAsync(Alice, "2026-07-20"));

        foreach (HttpClient client in new[] { Alice, Bob })
        {
            Assert.Equal(("2026-07-20", null, false), Asked(await ExchangeAsync(client)));
            Assert.Empty(await AlertsAsync(client, "urgent"));
        }

        Assert.Contains(("LoanExtended", RequestId, "Ladder", "Ally"), (await AlertsAsync(Bob)).Select(Read));
        Assert.Equal(HttpStatusCode.Conflict, await DeclineTimeAsync(Alice, "2026-07-20")); // said yes already
    }

    [Fact]
    public async Task Should_KeepTheDueDate_When_TheOwnerSaysNoToMoreTime()
    {
        await HandOverAsync();
        await LetItBecomeOverdueAsync();
        await AskForTimeAsync(Bob, "2026-07-20");
        await AskForTimeAsync(Bob, "2026-07-15");
        Assert.Equal(HttpStatusCode.Conflict, await DeclineTimeAsync(Alice, "2026-07-20")); // Bob asks for less now

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent],
            [await DeclineTimeAsync(Alice, "2026-07-15"), await DeclineTimeAsync(Alice, "2026-07-15")]);

        Assert.Equal(("2026-07-10", null, true), Asked(await ExchangeAsync(Bob)));
        Assert.Single(await AlertsAsync(Bob), alert => Read(alert) == ("MoreTimeDeclined", RequestId, "Ladder", "Ally"));
        Assert.Equal("BorrowedOverdue", Read(Assert.Single(await AlertsAsync(Bob, "urgent"))).Item1);
        Assert.Equal("LentOverdue", Read(Assert.Single(await AlertsAsync(Alice, "urgent"))).Item1);
        Assert.Equal(HttpStatusCode.NoContent, await AskForTimeAsync(Bob, "2026-07-15")); // may ask again
    }

    [Fact]
    public async Task Should_LetOnlyTheBorrowerAskAndOnlyTheOwnerAnswer()
    {
        Assert.Equal(HttpStatusCode.Conflict, await AskForTimeAsync(Bob, "2026-07-20")); // not lent yet
        await HandOverAsync();
        foreach (HttpClient client in new[] { Alice, Carol })
            Assert.Equal(HttpStatusCode.Forbidden, await AskForTimeAsync(client, "2026-07-20"));
        await AskForTimeAsync(Bob, "2026-07-20");
        foreach (HttpClient client in new[] { Bob, Carol })
            Assert.Equal(HttpStatusCode.Forbidden, await DeclineTimeAsync(client, "2026-07-20"));

        await ReturnAsync(Alice);
        Assert.Equal(JsonValueKind.Null, (await ExchangeAsync(Bob)).GetProperty("askedDueOn").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, await AskForTimeAsync(Bob, "2026-07-21"));
        Assert.Equal(HttpStatusCode.Conflict, await DeclineTimeAsync(Alice, "2026-07-20"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("soon")]
    [InlineData("2026-07-10")] // no later than agreed
    [InlineData("2027-07-02")]
    public async Task Should_SayWhatToCorrect_When_TheBorrowerAsksForAWrongDate(string? dueOn)
    {
        await HandOverAsync();
        Assert.Equal(HttpStatusCode.BadRequest, await AskForTimeAsync(Bob, dueOn));
        Assert.Equal(("2026-07-10", null, false), Asked(await ExchangeAsync(Alice)));
    }

    [Fact]
    public async Task Should_EnforceDueDateValidationBoundaries_When_ExtendingAskingOrDecliningMoreTime()
    {
        const string expectedError = "Choose a later date, up to a year from now.";
        await HandOverAsync();

        // Past date (before today 2026-07-01) is rejected on both PUT /due-date and PUT /more-time.
        using HttpResponseMessage pastExtend = await Alice.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/due-date", new { dueOn = "2026-06-30" });
        Assert.Equal(HttpStatusCode.BadRequest, pastExtend.StatusCode);
        Assert.Contains(expectedError, await pastExtend.Content.ReadAsStringAsync());

        using HttpResponseMessage pastAsk = await Bob.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/more-time", new { dueOn = "2026-06-30" });
        Assert.Equal(HttpStatusCode.BadRequest, pastAsk.StatusCode);
        Assert.Contains(expectedError, await pastAsk.Content.ReadAsStringAsync());

        // due == exchange.DueOn ("2026-07-10"): idempotent 204 on PUT /due-date, rejected 400 on PUT /more-time.
        Assert.Equal(HttpStatusCode.NoContent, await ExtendLoanAsync(Alice, "2026-07-10"));
        using HttpResponseMessage sameDateAsk = await Bob.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/more-time", new { dueOn = "2026-07-10" });
        Assert.Equal(HttpStatusCode.BadRequest, sameDateAsk.StatusCode);
        Assert.Contains(expectedError, await sameDateAsk.Content.ReadAsStringAsync());

        // POST /more-time/refusal rejects malformed dates with 400, but accepts valid past ISO dates.
        using HttpResponseMessage invalidDecline = await Alice.PostAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/more-time/refusal", new { dueOn = "not-a-date" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidDecline.StatusCode);
        Assert.Contains(expectedError, await invalidDecline.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, await AskForTimeAsync(Bob, "2026-07-15"));
        Clock.Advance(TimeSpan.FromDays(20)); // today is now 2026-07-21, so 2026-07-15 is in the past
        Assert.Equal(HttpStatusCode.Conflict, await DeclineTimeAsync(Alice, "2026-06-01"));
        Assert.Equal(HttpStatusCode.NoContent, await DeclineTimeAsync(Alice, "2026-07-15"));
    }

    private static (string?, string?, bool) Asked(JsonElement exchange) => (
        exchange.GetProperty("dueOn").GetString(), exchange.GetProperty("askedDueOn").GetString(),
        exchange.GetProperty("isOverdue").GetBoolean());

    private Task<HttpStatusCode> AskForTimeAsync(HttpClient client, string? dueOn) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/more-time", new { dueOn }));

    private Task<HttpStatusCode> DeclineTimeAsync(HttpClient client, string? dueOn) =>
        StatusOfAsync(client.PostAsJsonAsync($"/api/v1/exchanges/{RequestId}/more-time/refusal", new { dueOn }));

    private Task<HttpStatusCode> ExtendLoanAsync(HttpClient client, string? dueOn) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/due-date", new { dueOn }));

    private async Task LetItBecomeOverdueAsync()
    {
        Clock.Advance(TimeSpan.FromDays(10));
        await WaitForAsync(async () => (await AlertsAsync(Alice, "urgent")).Length == 1 &&
                                       (await AlertsAsync(Bob, "urgent")) is [var alert] &&
                                       alert.GetProperty("kind").GetString() == "BorrowedOverdue");
    }

    private static (string?, bool, bool) Handover(JsonElement exchange) => (
        exchange.GetProperty("status").GetString(), exchange.GetProperty("youConfirmed").GetBoolean(),
        exchange.GetProperty("otherConfirmed").GetBoolean());

    private static async Task<JsonElement[]> LoansAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/loans")).EnumerateArray()];

    private async Task<JsonElement[]> NearbyAsync(string filter = "") =>
        [
            .. (await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/nearby?place=Cork&radiusKm=10{filter}"))
            .GetProperty("listings").EnumerateArray()
        ];

    private async Task<Guid> PublishAnotherAsync()
    {
        var id = Guid.NewGuid();
        using HttpResponseMessage response = await SaveListingAsync("", "Drill", id: id);
        response.EnsureSuccessStatusCode();
        return id;
    }

    private static Task<HttpStatusCode> AskForAsync(HttpClient client, Guid listing, Guid id) =>
        StatusOfAsync(client.PutAsJsonAsync(
            $"/api/v1/requests/{id}", new { listingId = listing, purpose = "Painting", timing = "Saturday" }));

    /// <returns>The request for something else that Bob has on loan now.</returns>
    private async Task<Guid> LendAnotherAsync(string returnBy)
    {
        Guid id = Guid.NewGuid(), terms = Guid.NewGuid();
        await AskForAsync(Bob, await PublishAnotherAsync(), id);
        await AnswerAsync(Alice, accept: true, id: id);
        await ProposeAsync(Bob, id: terms, exchange: id, returnBy: returnBy);
        await AgreeAsync(Alice, terms, id);
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Alice, terms, id));
        Assert.Equal(HttpStatusCode.NoContent, await ConfirmAsync(Bob, terms, id));
        return id;
    }
}
