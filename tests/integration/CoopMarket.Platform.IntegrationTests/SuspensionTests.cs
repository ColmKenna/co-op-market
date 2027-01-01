using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers suspending and reinstating members, and what that means for everyone else.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SuspensionTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string Reason = "You sold a borrowed drill";
    private const string PrivateNote = "Third time, see the case";

    private HttpClient _administrator = null!;
    private Guid _alice;
    private Guid _bob;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _administrator = SignInAs("root", "SysAdmin");
        _alice = await MemberIdAsync(Alice);
        _bob = await MemberIdAsync(Bob);
    }

    [Fact]
    public async Task Should_HideTheMemberEverywhere_And_BringBackWhatWasThere()
    {
        Guid unavailable = Guid.NewGuid();
        (await SaveListingAsync("", "Drill", id: unavailable)).Dispose();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/listings/{unavailable}/availability", new { isAvailable = false })));
        string photo = await PhotoAsync();
        HttpClient visitor = OpenVisitor();
        Assert.Equal(1, await CountNearbyAsync(visitor));

        Guid id = await SuspendAsync(_alice);

        foreach (HttpClient other in new[] { Carol, visitor })
        {
            Assert.Equal(0, await CountNearbyAsync(other));
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(other.GetAsync($"/api/v1/listings/{ListingId}")));
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(other.GetAsync(photo)));
        }

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/members/{_alice}")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/members/{_alice}/reviews")));
        Assert.Equal(0, await CountListingsAsync(Carol));
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync(Carol));
        Assert.Equal(2, await CountListingsAsync(Alice));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Alice.GetAsync(photo)));
        Assert.True((await _administrator.GetFromJsonAsync<JsonElement>($"/api/v1/members/{_alice}")).GetProperty("isSuspended").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await ReinstateAsync(id));

        Assert.Equal(1, await CountNearbyAsync(visitor));
        Assert.True(await IsOfferedAsync());
        Assert.False((await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{unavailable}")).GetProperty("isAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Carol.GetAsync($"/api/v1/members/{_alice}")));
        Assert.Equal(HttpStatusCode.NoContent, await AskAsync(Carol));
    }

    /// <summary>Every change that the API offers. Decide about a new one, and add it here.</summary>
    [Fact]
    public async Task Should_AllowASuspendedMemberOnlyWhatWasDecided()
    {
        string[] allowed =
        [
            "DELETE /api/v1/listings/{id:guid}",
            "DELETE /api/v1/listings/{id:guid}/interest",
            "DELETE /api/v1/members/me",
            "DELETE /api/v1/members/me/verifications/{id:guid}",
            "DELETE /api/v1/members/{id:guid}/block",
            "DELETE /api/v1/members/{id:guid}/vouch",
            "POST /api/v1/alerts/seen",
            "POST /api/v1/claims/{id:guid}/acceptance",
            "POST /api/v1/claims/{id:guid}/withdrawal",
            "POST /api/v1/exchanges/{id:guid}/giving-up",
            "POST /api/v1/exchanges/{id:guid}/more-time/refusal",
            "POST /api/v1/exchanges/{id:guid}/payment/check",
            "POST /api/v1/exchanges/{id:guid}/return",
            "POST /api/v1/payouts/check",
            "POST /api/v1/payouts/link",
            "POST /api/v1/members/me/area-prompt",
            "POST /api/v1/members/me/export",
            "POST /api/v1/members/me/pause",
            "POST /api/v1/members/me/reopen",
            "PUT /api/v1/alerts/email-preferences",
            "PUT /api/v1/claims/{id:guid}/answers/{questionId:guid}",
            "PUT /api/v1/claims/{id:guid}/statements/{statementId:guid}",
            "PUT /api/v1/claims/{id:guid}/wanted",
            "PUT /api/v1/exchanges/{id:guid}/due-date",
            "PUT /api/v1/exchanges/{id:guid}/messages/{messageId:guid}",
            "PUT /api/v1/exchanges/{id:guid}/more-time",
            "PUT /api/v1/members/me",
            "PUT /api/v1/orders/{id:guid}/status",
            "PUT /api/v1/orders/{id:guid}/payments/{paymentId:guid}",
            "POST /api/v1/orders/{id:guid}/payments/{paymentId:guid}/undoing",
            "PUT /api/v1/orders/{id:guid}/credit-notes/{noteId:guid}",
            "POST /api/v1/orders/{id:guid}/receipt",
            "PUT /api/v1/orders/{id:guid}/dispute/messages/{messageId:guid}",
            "POST /api/v1/orders/{id:guid}/dispute/closing",
            "PUT /api/v1/orders/{id:guid}/withdrawals/{withdrawalId:guid}",
            "PUT /api/v1/members/{id:guid}/block",
            "PUT /api/v1/reports/{id:guid}"
        ];
        string[] blocked =
        [
            "DELETE /api/v1/commerce/territories/{id:guid}/assignments/{salespersonId:guid}",
            "DELETE /api/v1/exchanges/{id:guid}/handover",
            "DELETE /api/v1/locations/mine/{locationId:guid}",
            "DELETE /api/v1/meetings/blocked-time/{id:guid}",
            "DELETE /api/v1/projects/{id:guid}/commitments/mine",
            "DELETE /api/v1/cart/products/{id:guid}",
            "POST /api/v1/buying-groups",
            "POST /api/v1/buying-groups/{id:guid}/bulk-request",
            "POST /api/v1/buying-groups/{id:guid}/bulk-request/reopen",
            "POST /api/v1/buying-groups/{id:guid}/commit",
            "POST /api/v1/buying-groups/{id:guid}/dismiss",
            "POST /api/v1/buying-groups/{id:guid}/dissolve",
            "POST /api/v1/buying-groups/{id:guid}/order/confirm-receipt",
            "POST /api/v1/buying-groups/{id:guid}/order/dispute",
            "POST /api/v1/buying-groups/{id:guid}/shortfall-decision",
            "POST /api/v1/buying-groups/{id:guid}/voting/open",
            "PUT /api/v1/buying-groups/{id:guid}/vote",
            "POST /api/v1/buying-groups/{id:guid}/join",
            "POST /api/v1/buying-groups/{id:guid}/messages",
            "PUT /api/v1/buying-groups/{id:guid}/preferences/{productId:guid}",
            "POST /api/v1/cart/products/{id:guid}",
            "POST /api/v1/cart/orders/{id:guid}",
            "POST /api/v1/cart/reopening",
            "POST /api/v1/cart/repair",
            "POST /api/v1/checkout",
            "POST /api/v1/checkout/review",
            "PUT /api/v1/cart/products/{id:guid}",
            "PUT /api/v1/credit",
            "PUT /api/v1/credit/buyers/{id:guid}",
            "POST /api/v1/catalogue/categories/{id:guid}/visits",
            "PUT /api/v1/catalogue/products/{id:guid}/restock",
            "DELETE /api/v1/catalogue/products/{id:guid}/restock",
            "PUT /api/v1/catalogue/me/delivery",
            "PUT /api/v1/catalogue/me/group-requests/{requestId:guid}/offer",
            "POST /api/v1/catalogue/me/group-requests/{requestId:guid}/decline",
            "POST /api/v1/catalogue/me/group-requests/{requestId:guid}/shortfall-decision",
            "PUT /api/v1/catalogue/me/group-orders/{orderId:guid}/status",
            "POST /api/v1/catalogue/me/products",
            "POST /api/v1/catalogue/me/products/{id:guid}/actions",
            "POST /api/v1/catalogue/me/products/{id:guid}/images",
            "PUT /api/v1/catalogue/me/products/{id:guid}",
            "PUT /api/v1/catalogue/me/products/{id:guid}/prices",
            "PUT /api/v1/catalogue/me/products/{id:guid}/inventory",
            "POST /api/v1/commerce/affiliations/{id:guid}/decision",
            "POST /api/v1/commerce/affiliations/{id:guid}/ending",
            "POST /api/v1/commerce/locations",
            "POST /api/v1/locations/mine/{locationId:guid}",
            "POST /api/v1/locations/{id:guid}/visits",
            "POST /api/v1/locations/{id:guid}/visits/{visitId:guid}/link-order",
            "POST /api/v1/commerce/reports/sales-team/{salespersonId:guid}/coaching-notes",
            "POST /api/v1/commerce/territories",
            "POST /api/v1/commerce/territories/{id:guid}/assignments",
            "POST /api/v1/commerce/territories/{id:guid}/deactivate",
            "POST /api/v1/meetings",
            "POST /api/v1/meetings/{id:guid}/accept",
            "POST /api/v1/meetings/{id:guid}/cancel",
            "POST /api/v1/meetings/{id:guid}/decline",
            "POST /api/v1/meetings/{id:guid}/reschedule",
            "POST /api/v1/meetings/blocked-time",
            "POST /api/v1/meetings/outreach",
            "POST /api/v1/pipeline",
            "POST /api/v1/exchanges/{id:guid}/closing",
            "POST /api/v1/exchanges/{id:guid}/handover-plans/{planId:guid}/acceptance",
            "POST /api/v1/exchanges/{id:guid}/payment",
            "POST /api/v1/exchanges/{id:guid}/payment/expire",
            "POST /api/v1/exchanges/{id:guid}/proposals/{messageId:guid}/acceptance",
            "POST /api/v1/moderation/cases/{id:guid}/closing",
            "POST /api/v1/moderation/cases/{id:guid}/conversation",
            "POST /api/v1/moderation/cases/{id:guid}/review",
            "POST /api/v1/moderation/claims/{id:guid}/conversation",
            "POST /api/v1/moderation/claims/{id:guid}/decision",
            "POST /api/v1/moderation/refunds/{id:guid}/retry",
            "POST /api/v1/moderation/refunds/{id:guid}/settlement",
            "POST /api/v1/projects/{id:guid}/cancel",
            "POST /api/v1/projects/{id:guid}/close",
            "POST /api/v1/projects/{id:guid}/commitments",
            "POST /api/v1/projects/{id:guid}/waitlist",
            "POST /api/v1/requests/{id:guid}/extension",
            "POST /api/v1/suspensions/{id:guid}/ending",
            "POST /api/v1/verifications/{id:guid}/decision",
            "PUT /api/v1/commerce/affiliations/{id:guid}",
            "PUT /api/v1/commerce/locations/{id:guid}/primary-salesperson",
            "PUT /api/v1/commerce/me/business",
            "PUT /api/v1/commerce/me/roles",
            "PUT /api/v1/commerce/territories/{id:guid}",
            "PUT /api/v1/exchanges/{id:guid}/claims/{claimId:guid}",
            "PUT /api/v1/exchanges/{id:guid}/handover",
            "PUT /api/v1/exchanges/{id:guid}/handover-plans/{planId:guid}",
            "PUT /api/v1/exchanges/{id:guid}/proposals/{messageId:guid}",
            "PUT /api/v1/exchanges/{id:guid}/review",
            "PUT /api/v1/meetings/{id:guid}/log",
            "PUT /api/v1/meetings/{id:guid}/private-notes",
            "PUT /api/v1/orders/{id:guid}/ratings/{ratingId:guid}",
            "PUT /api/v1/pipeline/{id:guid}/stage",
            "PUT /api/v1/listings/{id:guid}",
            "PUT /api/v1/listings/{id:guid}/availability",
            "PUT /api/v1/listings/{id:guid}/details",
            "PUT /api/v1/listings/{id:guid}/interest",
            "PUT /api/v1/members/me/area",
            "PUT /api/v1/members/me/verifications/{id:guid}",
            "PUT /api/v1/members/{id:guid}/champion",
            "PUT /api/v1/members/{id:guid}/vouch",
            "PUT /api/v1/moderation/cases/{id:guid}/severity",
            "PUT /api/v1/moderation/claims/{id:guid}/questions/{questionId:guid}",
            "PUT /api/v1/projects/{id:guid}",
            "PUT /api/v1/projects/{id:guid}/reviews/{subjectId:guid}",
            "PUT /api/v1/requests/{id:guid}",
            "PUT /api/v1/requests/{id:guid}/answer",
            "PUT /api/v1/suspensions/{id:guid}"
        ];
        string[] offered = await WithAsync<EndpointDataSource, string[]>(source => Task.FromResult<string[]>(
        [
            .. from endpoint in source.Endpoints.OfType<RouteEndpoint>()
            from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"]
            let path = "/" + endpoint.RoutePattern.RawText!.Trim('/')
            where path.StartsWith("/api/") && method is not ("GET" or "HEAD" or "OPTIONS")
            select $"{method} {path}"
        ]));
        Assert.Equal(allowed.Concat(blocked).Order(StringComparer.Ordinal), offered.Order(StringComparer.Ordinal));

        await SuspendAsync(_alice);

        // With every role, so that only the suspension can be in the way.
        HttpClient alice = SignInAs("alice", "SysAdmin+Moderator");
        foreach (string change in blocked)
            Assert.Equal((change, HttpStatusCode.Forbidden), (change, await TryAsync(alice, change)));
        // Without a role, because the staff can't delete their account.
        foreach (string change in allowed)
            Assert.NotEqual((change, HttpStatusCode.Forbidden), (change, await TryAsync(Alice, change)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_CloseWhatHasNotChangedHands_And_TellTheOtherMemberOnce(bool isSharer)
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await AgreeOnAsync("Eggs");
        (HttpClient suspended, HttpClient other, Guid id) = isSharer ? (Alice, Bob, _alice) : (Bob, Alice, _bob);
        int before = (await AlertsAsync(other)).Length;

        await SuspendAsync(id);
        await FinishAsync();

        JsonElement[] alerts = await AlertsAsync(other);
        Assert.Equal(before + 1, alerts.Length);
        Assert.Equal(("MemberUnavailable", RequestId, "Ladder", isSharer ? "Ally" : "Bobby"), Read(alerts[0]));
        JsonElement exchange = await ExchangeAsync(other);
        Assert.Equal("Cancelled", exchange.GetProperty("status").GetString());
        Assert.True(exchange.GetProperty("wasMemberUnavailable").GetBoolean());
        JsonElement request = await RequestAsync(other);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("memberId").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, await WriteAsync(suspended, "Hello?"));
        Assert.Equal(!isSharer, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")) == HttpStatusCode.OK);
        if (!isSharer)
            Assert.True(await IsOfferedAsync());
        Assert.Equal(("AccountSuspended", id, "", null), Read((await AlertsAsync(suspended))[0]));
        Assert.DoesNotContain("drill", string.Concat(alerts) + exchange + request);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_CloseAnOpenRequest_And_KeepItClosedAfterwards(bool isSharer)
    {
        await AskAsync(Bob);
        HttpClient other = isSharer ? Bob : Alice;

        Guid id = await SuspendAsync(isSharer ? _alice : _bob);
        await FinishAsync();

        Assert.Equal("MemberUnavailable", (await RequestAsync(other)).GetProperty("status").GetString());
        Assert.Single(await AlertsAsync(other), alert => Read(alert).Item1 == "MemberUnavailable");
        await ReinstateAsync(id);
        await FinishAsync();
        Assert.Equal("MemberUnavailable", (await RequestAsync(other)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(Alice, accept: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_LetALoanCarryOnUntilItIsBack(bool isOwner)
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await HandOverAsync();
        (HttpClient suspended, HttpClient other, Guid id) = isOwner ? (Alice, Bob, _alice) : (Bob, Alice, _bob);

        await SuspendAsync(id);
        await FinishAsync();

        Assert.Equal(
            ("MemberSuspended", RequestId, "Ladder", isOwner ? "Ally" : "Bobby"),
            Read(Assert.Single(await AlertsAsync(other), alert => Read(alert).Item1 == "MemberSuspended")));
        JsonElement exchange = await ExchangeAsync(other);
        Assert.Equal("OnLoan", exchange.GetProperty("status").GetString());
        Assert.True(exchange.GetProperty("isOtherSuspended").GetBoolean());
        Assert.DoesNotContain("drill", exchange.GetRawText());
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/due-date", new { dueOn = "2026-07-12" })));
        foreach (HttpClient client in new[] { suspended, other })
            Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(client, "Saturday at ten?"));

        Clock.Advance(TimeSpan.FromDays(12));
        await WaitForAsync(async () => (await AlertsAsync(Bob, "urgent")).Length > 0);

        Assert.Equal(HttpStatusCode.NoContent, await ReturnAsync(Alice));
        Assert.Equal("Completed", await ExchangeStatusAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await WriteAsync(suspended, "One more thing"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(
            suspended.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/review", new { rating = 1, comment = "Mean" })));
    }

    [Fact]
    public async Task Should_ShowTheReasonToTheMemberAndTheNoteOnlyToAdministrators()
    {
        Assert.Equal(JsonValueKind.Null, (await OwnAsync(Alice)).ValueKind);

        Guid id = await SuspendAsync(_alice);

        JsonElement own = await OwnAsync(Alice);
        Assert.Equal(Reason, own.GetProperty("reason").GetString());
        Assert.Equal("help@coop-market.example", own.GetProperty("contactEmail").GetString());
        Assert.DoesNotContain(PrivateNote, own.GetRawText());
        Assert.Equal(JsonValueKind.Null, (await OwnAsync(Bob)).ValueKind);
        JsonElement running = Assert.Single(
            (await _administrator.GetFromJsonAsync<JsonElement>("/api/v1/suspensions")).GetProperty("running").EnumerateArray());
        Assert.Equal((_alice, "Ally"), (running.GetProperty("memberId").GetGuid(), running.GetProperty("memberName").GetString()));
        Assert.Equal(PrivateNote, Assert.Single(await HistoryAsync(_alice)).GetProperty("privateNote").GetString());

        await ReinstateAsync(id);

        Assert.Equal(JsonValueKind.Null, (await OwnAsync(Alice)).ValueKind);
        Assert.Equal(("AccountReinstated", _alice, "", null), Read((await AlertsAsync(Alice))[0]));
        JsonElement ended = Assert.Single(await HistoryAsync(_alice));
        Assert.Equal(("root", "root"), (ended.GetProperty("startedBy").GetString(), ended.GetProperty("endedBy").GetString()));
        Assert.Empty((await _administrator.GetFromJsonAsync<JsonElement>("/api/v1/suspensions")).GetProperty("running").EnumerateArray());
    }

    [Fact]
    public async Task Should_KeepOneRecord_When_TwoAdministratorsActAtOnce()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        HttpClient colleague = SignInAs("admin", "SysAdmin");

        HttpStatusCode[] started = await Task.WhenAll(
            TrySuspendAsync(_alice, first), TrySuspendAsync(_alice, second, client: colleague));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], started.Order());
        Guid id = Assert.Single(await HistoryAsync(_alice)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await TrySuspendAsync(_alice, id)); // the same form, sent twice
        Assert.Single(await AlertsAsync(Alice));

        HttpStatusCode[] ended = await Task.WhenAll(ReinstateAsync(id), ReinstateAsync(id, colleague));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], ended.Order());
        Assert.Equal(2, (await AlertsAsync(Alice)).Length);
    }

    [Fact]
    public async Task Should_CloseARequest_When_ItWasSentAtTheSameMoment()
    {
        Task<HttpStatusCode> asking = AskAsync(Bob);
        await Task.WhenAll(asking, SuspendAsync(_alice));

        if (await asking != HttpStatusCode.NoContent)
            return; // The suspension was first, and the listing was gone.

        await WaitForAsync(async () => (await RequestAsync(Bob)).GetProperty("status").GetString() == "MemberUnavailable");
        await FinishAsync();
        Assert.Single(await AlertsAsync(Bob));
    }

    [Fact]
    public async Task Should_CatchUp_When_AStepWasInterrupted()
    {
        await SuspendAsync(_alice);
        await FinishAsync();
        await WithAsync<SharingDbContext, int>(
            db => db.Listings.ExecuteUpdateAsync(update => update.SetProperty(listing => listing.IsHidden, false)));
        Assert.Equal(1, await CountNearbyAsync(OpenVisitor()));
        await WithAsync<MembersDbContext, int>(
            db => db.Suspensions.ExecuteUpdateAsync(update => update.SetProperty(suspension => suspension.MustApply, true)));

        await FinishAsync();

        Assert.Equal(0, await CountNearbyAsync(OpenVisitor()));
    }

    [Fact]
    public async Task Should_RefuseAnyoneWhoIsNotAnAdministrator_And_AdministratorsAboutThemselves()
    {
        foreach (HttpClient client in new[] { Carol, SignInAs("mod", "Moderator") })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await TrySuspendAsync(_alice, Guid.NewGuid(), client: client));
            Assert.Equal(HttpStatusCode.Forbidden, await ReinstateAsync(Guid.NewGuid(), client));
            foreach (string path in new[] { "suspensions", $"members/{_alice}/suspensions", "moderation/escalations" })
                Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.GetAsync("/api/v1/" + path)));
        }

        HttpClient alice = SignInAs("alice", "SysAdmin");
        Assert.Equal(HttpStatusCode.Forbidden, await TrySuspendAsync(_alice, Guid.NewGuid(), client: alice));
        Guid id = await SuspendAsync(_alice);
        Assert.Equal(HttpStatusCode.Forbidden, await ReinstateAsync(id, alice));
        Assert.NotEqual(JsonValueKind.Null, (await OwnAsync(Alice)).ValueKind);
    }

    [Fact]
    public async Task Should_SayWhatIsMissing_When_ThereIsNoReason()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await TrySuspendAsync(_alice, Guid.NewGuid(), client: SignInAs("", "SysAdmin")));
        Assert.Equal(["reason"], await ErrorsAsync(SendAsync(_alice, Guid.NewGuid(), " ")));
        Assert.Equal(["privateNote", "reason"], await ErrorsAsync(
            SendAsync(_alice, Guid.NewGuid(), new string('x', 1001), new string('x', 1001))));
        Assert.Equal(HttpStatusCode.NotFound, await TrySuspendAsync(Guid.NewGuid(), Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, await ReinstateAsync(Guid.NewGuid()));
        Assert.Empty(await HistoryAsync(_alice));
    }

    [Fact]
    public async Task Should_NormalizeWhitespacePrivateNoteToNull_When_Suspending()
    {
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(SendAsync(_alice, Guid.NewGuid(), privateNote: "   ")));

        JsonElement saved = Assert.Single(await HistoryAsync(_alice));
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("privateNote").ValueKind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task Should_RejectOutOfRangePage_When_ListingRunningSuspensions(int page)
    {
        using HttpResponseMessage response = await _administrator.GetAsync($"/api/v1/suspensions?page={page}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Equal(["page"], errors.EnumerateObject().Select(error => error.Name));
        Assert.Equal(
            ["Choose a page from 1 to 1000."],
            errors.GetProperty("page").EnumerateArray().Select(message => message.GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_DecideAboutWhatAModeratorPassedOn(bool isSuspended)
    {
        HttpClient moderator = SignInAs("mod", "Moderator");
        Guid dismissed = await ReportAsync(Bob, _alice, moderator, "Dismissed");
        Guid id = await ReportAsync(Bob, _alice, moderator, "Escalated");
        Assert.Equal([id], await EscalatedAsync());
        Assert.Equal(HttpStatusCode.Conflict, await TrySuspendAsync(_alice, Guid.NewGuid(), dismissed));
        Assert.Equal(HttpStatusCode.Conflict, await TrySuspendAsync(_bob, Guid.NewGuid(), id));
        Assert.Equal(["note"], await ErrorsAsync(
            _administrator.PostAsJsonAsync($"/api/v1/moderation/cases/{id}/review", new { note = " " })));
        Assert.Equal(HttpStatusCode.Forbidden, await DeclineAsync(id, moderator));

        Assert.Equal(
            HttpStatusCode.NoContent,
            isSuspended ? await TrySuspendAsync(_alice, Guid.NewGuid(), id) : await DeclineAsync(id, _administrator));

        Assert.Empty(await EscalatedAsync());
        Assert.Equal(HttpStatusCode.Conflict, await DeclineAsync(id, _administrator));
        JsonElement moderated = await moderator.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/cases/{id}");
        Assert.Equal(isSuspended ? "Suspended" : "NotSuspended", moderated.GetProperty("review").GetString());
        Assert.Equal(isSuspended ? null : "A warning is enough", moderated.GetProperty("reviewNote").GetString());
        Assert.DoesNotContain(PrivateNote, moderated.GetRawText());
        Assert.Contains(
            ("Reviewed", "root"),
            moderated.GetProperty("events").EnumerateArray()
                .Select(step => (step.GetProperty("kind").GetString()!, step.GetProperty("accountId").GetString()!)));
        Assert.Equal(isSuspended, (await OwnAsync(Alice)).ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Should_ForgetASuspensionSixYearsAfterItEnded_ButNeverARunningOne()
    {
        await ReinstateAsync(await SuspendAsync(_alice));
        await SuspendAsync(_bob);
        await FinishAsync();

        Clock.Advance(TimeSpan.FromDays(6 * 365));
        await FinishAsync();
        Assert.Single(await HistoryAsync(_alice));

        Clock.Advance(TimeSpan.FromDays(3));
        await WaitForAsync(async () => (await HistoryAsync(_alice)).Length == 0);
        Assert.Single(await HistoryAsync(_bob));
    }

    /// <summary>Lets the job finish what the last change set off.</summary>
    private async Task FinishAsync()
    {
        Clock.Advance(TimeSpan.FromMinutes(2));
        await WaitForAsync(async () => !await WithAsync<MembersDbContext, bool>(
            db => db.Suspensions.AnyAsync(suspension => suspension.MustApply)));
    }

    private static async Task<HttpStatusCode> TryAsync(HttpClient client, string change)
    {
        string[] parts = change.Split(' ');
        string path = System.Text.RegularExpressions.Regex.Replace(parts[1], "{\\w+:guid}", _ => Guid.NewGuid().ToString());
        // Anything but a form for these would be refused before their own rules count.
        bool takesForm = change.Contains("/statements/") || change.Contains("/claims/{claimId");
        using var request = new HttpRequestMessage(new HttpMethod(parts[0]), path)
        {
            Content = takesForm ? new MultipartFormDataContent { { new StringContent("x"), "text" } } : JsonContent.Create(new { })
        };
        return await StatusOfAsync(client.SendAsync(request));
    }

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        // Answers with the profile that they already have.
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ignored" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<string> PhotoAsync()
    {
        JsonElement listing = await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/listings/{ListingId}");
        return $"/api/v1/listings/{ListingId}/photos/{listing.GetProperty("photoIds")[0].GetGuid()}";
    }

    private static async Task<int> CountNearbyAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/listings/nearby?place=Cork&radiusKm=25&availableOnly=true"))
        .GetProperty("listings").EnumerateArray().Count(listing => listing.GetProperty("title").GetString() == "Ladder");

    private async Task<int> CountListingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/listings?memberId={_alice}"))
            .GetProperty("listings").GetArrayLength();

    private Task<HttpResponseMessage> SendAsync(
        Guid memberId, Guid id, string reason = Reason, string privateNote = PrivateNote, Guid? caseId = null, HttpClient? client = null) =>
        (client ?? _administrator).PutAsJsonAsync($"/api/v1/suspensions/{id}", new { memberId, reason, privateNote, caseId });

    private Task<HttpStatusCode> TrySuspendAsync(Guid memberId, Guid id, Guid? caseId = null, HttpClient? client = null) =>
        StatusOfAsync(SendAsync(memberId, id, caseId: caseId, client: client));

    /// <returns>The suspension.</returns>
    private async Task<Guid> SuspendAsync(Guid memberId)
    {
        Guid id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await TrySuspendAsync(memberId, id));
        return id;
    }

    private Task<HttpStatusCode> ReinstateAsync(Guid id, HttpClient? client = null) =>
        StatusOfAsync((client ?? _administrator).PostAsync($"/api/v1/suspensions/{id}/ending", null));

    private static async Task<JsonElement> OwnAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension")).GetProperty("current");

    private async Task<JsonElement[]> HistoryAsync(Guid memberId) =>
        [.. (await _administrator.GetFromJsonAsync<JsonElement>($"/api/v1/members/{memberId}/suspensions")).GetProperty("suspensions").EnumerateArray()];

    private async Task<Guid[]> EscalatedAsync() =>
    [
        .. (await _administrator.GetFromJsonAsync<JsonElement>("/api/v1/moderation/escalations")).GetProperty("cases")
        .EnumerateArray().Select(moderated => moderated.GetProperty("id").GetGuid())
    ];

    private static Task<HttpStatusCode> DeclineAsync(Guid id, HttpClient client) => StatusOfAsync(
        client.PostAsJsonAsync($"/api/v1/moderation/cases/{id}/review", new { note = " A warning is enough " }));

    /// <returns>The case, which the moderator has closed.</returns>
    private static async Task<Guid> ReportAsync(HttpClient reporter, Guid memberId, HttpClient moderator, string outcome)
    {
        using HttpResponseMessage response = await reporter.PutAsJsonAsync(
            $"/api/v1/reports/{Guid.NewGuid()}",
            new { subjectType = "Member", subjectId = memberId, reason = "Dishonest", details = "Sold my drill" });
        response.EnsureSuccessStatusCode();
        Guid id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caseId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            moderator.PostAsJsonAsync($"/api/v1/moderation/cases/{id}/closing", new { outcome, note = "Look", reportCount = 1 })));
        return id;
    }
}
