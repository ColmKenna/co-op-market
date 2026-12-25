using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Characterization tests locking in Exchanges lifecycle edge cases before structural refactoring.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ExchangesLifecycleCharacterizationTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    [Fact]
    public async Task Should_CloseOpenAndArrangingOnly_When_CloseForListingIsCalled()
    {
        Guid arrangingId = Guid.NewGuid(), agreedId = Guid.NewGuid();
        HttpClient dan = await SignInAsync("dan", "Danny");

        await AskAsync(Bob); // remains Open
        await AskAsync(Carol, id: arrangingId);
        await AnswerAsync(Alice, accept: true, id: arrangingId); // Arranging
        await AskAsync(dan, id: agreedId);
        await AnswerAsync(Alice, accept: true, id: agreedId);
        var terms = Guid.NewGuid();
        await ProposeAsync(dan, "Jam", id: terms, exchange: agreedId);
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, terms, agreedId)); // Agreed

        await WithAsync<Requests, bool>(async requests =>
        {
            await requests.CloseForListingAsync(ListingId, CancellationToken.None);
            return true;
        });

        Assert.Equal("ListingRemoved", await StatusAsync());
        Assert.Equal(("ListingRemoved", RequestId, "Ladder", "Ally"), Read(Assert.Single(await AlertsAsync(Bob))));

        JsonElement arranging = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{arrangingId}");
        Assert.Equal("Abandoned", arranging.GetProperty("status").GetString());
        Assert.False(arranging.GetProperty("closedByYou").GetBoolean());
        Assert.Equal(("ListingRemoved", arrangingId, "Ladder", "Ally"), Read((await AlertsAsync(Carol))[0]));

        JsonElement agreed = await dan.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{agreedId}");
        Assert.Equal("Agreed", agreed.GetProperty("status").GetString());
        Assert.DoesNotContain(await AlertsAsync(dan), alert => alert.GetProperty("kind").GetString() == "ListingRemoved");
    }

    [Fact]
    public async Task Should_SkipExpiredOpenRequest_When_CloseForListingIsCalled()
    {
        await AskAsync(Bob, daysOpen: 2);
        Clock.Advance(TimeSpan.FromDays(3));

        await WithAsync<Requests, bool>(async requests =>
        {
            await requests.CloseForListingAsync(ListingId, CancellationToken.None);
            return true;
        });

        Assert.Equal("Expired", await StatusAsync());
        Assert.DoesNotContain(await AlertsAsync(Bob), alert => alert.GetProperty("kind").GetString() == "ListingRemoved");
    }

    [Fact]
    public async Task Should_CloseOpenArrangingAndAgreedButKeepOnLoan_When_CloseForRemovedListingIsCalled()
    {
        Guid arrangingId = Guid.NewGuid(), agreedId = Guid.NewGuid(), onLoanId = Guid.NewGuid();
        HttpClient dan = await SignInAsync("dan", "Danny");
        HttpClient eve = await SignInAsync("eve", "Evie");

        await AskAsync(Bob); // Open
        await AskAsync(Carol, id: arrangingId);
        await AnswerAsync(Alice, accept: true, id: arrangingId); // Arranging
        await AskAsync(dan, id: agreedId);
        await AnswerAsync(Alice, accept: true, id: agreedId);
        await AskAsync(eve, id: onLoanId);
        await AnswerAsync(Alice, accept: true, id: onLoanId);

        var agreedTerms = Guid.NewGuid();
        await ProposeAsync(dan, "Jam", id: agreedTerms, exchange: agreedId);
        Assert.Equal(HttpStatusCode.NoContent, await AgreeAsync(Alice, agreedTerms, agreedId)); // Agreed

        await WithAsync<ExchangesDbContext, int>(async db =>
        {
            Exchange onLoan = await db.Exchanges.SingleAsync(exchange => exchange.Id == onLoanId);
            onLoan.HandOver(new DateOnly(2026, 7, 10), new DateOnly(2026, 7, 1));
            return await db.SaveChangesAsync();
        });

        await WithAsync<Requests, bool>(async requests =>
        {
            await requests.CloseForRemovedListingAsync(ListingId, CancellationToken.None);
            return true;
        });

        Assert.Equal("ListingRemoved", await StatusAsync());
        Assert.Equal(("ListingTakenDown", RequestId, "Ladder", null), Read(Assert.Single(await AlertsAsync(Bob))));

        JsonElement arranging = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{arrangingId}");
        Assert.Equal("Abandoned", arranging.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, arranging.GetProperty("closedByYou").ValueKind);
        Assert.Equal(("ListingTakenDown", arrangingId, "Ladder", null), Read((await AlertsAsync(Carol))[0]));

        JsonElement agreed = await dan.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{agreedId}");
        Assert.Equal("Cancelled", agreed.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, agreed.GetProperty("closedByYou").ValueKind);
        Assert.Equal(("ListingTakenDown", agreedId, "Ladder", null), Read((await AlertsAsync(dan))[0]));

        JsonElement onLoanExchange = await eve.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{onLoanId}");
        Assert.Equal("OnLoan", onLoanExchange.GetProperty("status").GetString());
        Assert.DoesNotContain(await AlertsAsync(eve), alert => alert.GetProperty("kind").GetString() == "ListingTakenDown");
    }

    [Fact]
    public async Task Should_EnforceHandoverPreconditionsAndIdempotency_When_ConfirmHandoverIsCalled()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        Guid terms = await AgreeOnAsync("Eggs");

        (Guid sharerId, Guid seekerId) = await WithAsync<ExchangesDbContext, (Guid, Guid)>(async db =>
        {
            ListingRequest request = await db.Requests.SingleAsync(item => item.Id == RequestId);
            return (request.SharerId, request.SeekerId);
        });

        Assert.False(await WithAsync<Loans, bool>(loans =>
            loans.ConfirmHandoverAsync(Guid.NewGuid(), terms, sharerId, CancellationToken.None)));
        Assert.False(await WithAsync<Loans, bool>(loans =>
            loans.ConfirmHandoverAsync(RequestId, Guid.NewGuid(), sharerId, CancellationToken.None)));

        Assert.True(await WithAsync<Loans, bool>(loans =>
            loans.ConfirmHandoverAsync(RequestId, terms, sharerId, CancellationToken.None)));
        // Idempotent repeat click before second member confirms
        Assert.True(await WithAsync<Loans, bool>(loans =>
            loans.ConfirmHandoverAsync(RequestId, terms, sharerId, CancellationToken.None)));

        Assert.True(await WithAsync<Loans, bool>(loans =>
            loans.ConfirmHandoverAsync(RequestId, terms, seekerId, CancellationToken.None)));
        Assert.Equal("OnLoan", await ExchangeStatusAsync());
        // Idempotent repeat click even after exchange transitioned to OnLoan
        Assert.True(await WithAsync<Loans, bool>(loans =>
            loans.ConfirmHandoverAsync(RequestId, terms, seekerId, CancellationToken.None)));
    }

    [Fact]
    public async Task Should_RejectMismatchedOrReplacedProposalsAndManageReservation_When_AgreeIsCalled()
    {
        Guid otherExchangeId = Guid.NewGuid();
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await AskAsync(Carol, id: otherExchangeId);
        await AnswerAsync(Alice, accept: true, id: otherExchangeId);

        Guid bobProposal = Guid.NewGuid(), carolProposal = Guid.NewGuid();
        await ProposeAsync(Bob, "Eggs", id: bobProposal);
        await ProposeAsync(Carol, "Honey", id: carolProposal, exchange: otherExchangeId);

        (Guid aliceId, Guid bobId) = await WithAsync<ExchangesDbContext, (Guid, Guid)>(async db =>
        {
            ListingRequest request = await db.Requests.SingleAsync(item => item.Id == RequestId);
            return (request.SharerId, request.SeekerId);
        });
        var today = new DateOnly(2026, 7, 1);

        // Proposal belonging to another exchange is rejected and leaves listing available
        Assert.False(await WithAsync<Conversations, bool>(conversations =>
            conversations.AgreeAsync(RequestId, carolProposal, aliceId, today, CancellationToken.None)));
        Assert.True(await IsOfferedAsync());

        // Self-authored proposal is rejected
        Assert.False(await WithAsync<Conversations, bool>(conversations =>
            conversations.AgreeAsync(RequestId, bobProposal, bobId, today, CancellationToken.None)));
        Assert.True(await IsOfferedAsync());

        // Replaced proposal fails transition while Arranging and releases the listing reservation
        Guid newerProposal = Guid.NewGuid();
        await ProposeAsync(Bob, "Jam", id: newerProposal);
        Assert.False(await WithAsync<Conversations, bool>(conversations =>
            conversations.AgreeAsync(RequestId, bobProposal, aliceId, today, CancellationToken.None)));
        Assert.True(await IsOfferedAsync());

        // Accepting the current proposal succeeds and is idempotent on repeat
        Assert.True(await WithAsync<Conversations, bool>(conversations =>
            conversations.AgreeAsync(RequestId, newerProposal, aliceId, today, CancellationToken.None)));
        Assert.True(await WithAsync<Conversations, bool>(conversations =>
            conversations.AgreeAsync(RequestId, newerProposal, aliceId, today, CancellationToken.None)));
        Assert.False(await IsOfferedAsync());

        // Failed agreement on a replaced proposal while earlier terms remain Agreed keeps the listing reserved
        Guid thirdProposal = Guid.NewGuid(), fourthProposal = Guid.NewGuid();
        await ProposeAsync(Bob, "Bread", id: thirdProposal);
        await ProposeAsync(Bob, "Cake", id: fourthProposal);
        Assert.False(await WithAsync<Conversations, bool>(conversations =>
            conversations.AgreeAsync(RequestId, thirdProposal, aliceId, today, CancellationToken.None)));
        Assert.False(await IsOfferedAsync());
    }

    [Fact]
    public async Task Should_ReturnExpectedExchangeContract_When_GetExchangeIsCalled()
    {
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        Guid textId = Guid.NewGuid(), deletedId = Guid.NewGuid(), agreedId = await AgreeOnAsync("Eggs");
        await WriteAsync(Bob, "See you tomorrow", textId);
        await WriteAsync(Alice, "Bring a bag", deletedId);
        Guid nextProposal = Guid.NewGuid();
        await ProposeAsync(Alice, "Jam", id: nextProposal, returnBy: "2026-07-15");

        await WithAsync<ExchangesDbContext, int>(db =>
            db.Messages.Where(message => message.Id == deletedId)
                .ExecuteUpdateAsync(update => update.SetProperty(message => message.IsDeleted, true)));

        JsonElement response = await ExchangeAsync(Bob);
        Assert.Equal("Agreed", response.GetProperty("status").GetString());
        Assert.Equal(agreedId, response.GetProperty("agreed").GetProperty("id").GetGuid());
        Assert.True(response.GetProperty("agreed").GetProperty("isYours").GetBoolean());
        Assert.Equal(nextProposal, response.GetProperty("proposed").GetProperty("id").GetGuid());
        Assert.False(response.GetProperty("proposed").GetProperty("isYours").GetBoolean());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("closedByYou").ValueKind);
        Assert.False(response.GetProperty("youConfirmed").GetBoolean());
        Assert.False(response.GetProperty("otherConfirmed").GetBoolean());
        Assert.True(response.GetProperty("canConfirm").GetBoolean());
        Assert.False(response.GetProperty("isOtherSuspended").GetBoolean());

        JsonElement[] messages = Messages(response);
        JsonElement deletedMessage = Assert.Single(messages, message => message.GetProperty("id").GetGuid() == deletedId);
        Assert.True(deletedMessage.GetProperty("isDeleted").GetBoolean());
        Assert.False(deletedMessage.GetProperty("isYours").GetBoolean());
        Assert.Equal("", deletedMessage.GetProperty("text").GetString());

        JsonElement normalMessage = Assert.Single(messages, message => message.GetProperty("id").GetGuid() == textId);
        Assert.False(normalMessage.GetProperty("isDeleted").GetBoolean());
        Assert.True(normalMessage.GetProperty("isYours").GetBoolean());
        Assert.Equal("See you tomorrow", normalMessage.GetProperty("text").GetString());
    }
}
