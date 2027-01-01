using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers members who delete their account, and what is left of them for everyone else.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class DepartureTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string Secret = "12 Hidden Lane";

    /// <summary>
    ///     Every table in the database, and what becomes of a member's rows. Decide about a new one, make
    ///     <see cref="Departures" /> do it, and add it here.
    /// </summary>
    private static readonly Dictionary<string, string> Tables = new()
    {
        ["alerts.Alerts"] = "Those sent to them are deleted",
        ["alerts.EmailPreferences"] = "Deleted",
        ["alerts.EmailQueue"] = "Deleted for the recipient, actor reference cleared on mail for others",
        ["catalogue.DeliverySettings"] = "Removed before the business is erased",
        ["catalogue.DeliveryFees"] = "Removed before the business is erased",
        ["catalogue.RestockRequests"] = "Deleted for the requester or with the product",
        ["catalogue.BuyingGroupMessages"] = "Deleted with the author or group",
        ["catalogue.BuyingGroups"] = "Deleted for the organiser",
        ["catalogue.BuyingGroupMembers"] = "Deleted for the member or with the group",
        ["catalogue.DismissedGroupSuggestions"] = "Deleted for the member or with the group",
        ["catalogue.BulkPurchaseRequests"] = "Deleted with the group",
        ["catalogue.BulkPurchaseRequestTargets"] = "Deleted with the group or targeted business",
        ["catalogue.SellerGroupOffers"] = "Deleted with the group or offering business",
        ["catalogue.BuyingGroupOfferVotes"] = "Deleted for the voter or with the group",
        ["catalogue.BuyingGroupCommitments"] = "Deleted for the member or with the group",
        ["catalogue.GroupOrders"] = "Deleted with the group or winning business",
        ["catalogue.GroupOrderManifests"] = "Deleted with the order or member",
        ["catalogue.CategoryVisits"] = "Deleted for the departing buyer",
        ["catalogue.Categories"] = "Shared taxonomy without member links",
        ["catalogue.ProductImages"] = "Deleted with the product",
        ["catalogue.PriceTier"] = "Deleted with the product",
        ["catalogue.OutgoingAlerts"] = "Removed before the business is erased",
        ["catalogue.ProductChanges"] = "Deleted with the product. Those they made for others stay without who made them",
        ["catalogue.Products"] = "Deleted before the business",
        ["commerce.Affiliations"] = "Deleted, as wholesaler or salesperson",
        ["commerce.MeetingRequests"] = "Deleted, as salesperson, retailer, or wholesaler",
        ["commerce.MeetingProductReferences"] = "Deleted with the meeting request",
        ["commerce.SalespersonCalendarEntries"] = "Deleted for the departing salesperson",
        ["commerce.PostMeetingLogs"] = "Deleted with the meeting request",
        ["commerce.PostMeetingLogEdits"] = "Deleted with the post-meeting log",
        ["commerce.SalesOpportunities"] = "Deleted for the departing salesperson, wholesaler, or retailer",
        ["commerce.SalesOpportunityTransitions"] = "Deleted with the sales opportunity",
        ["commerce.ProductOutreachMessages"] = "Deleted for the departing salesperson, retailer, or wholesaler",
        ["commerce.SalesCoachingNotes"] = "Deleted for the departing author, salesperson, or wholesaler",
        ["commerce.SalesTerritories"] = "Deleted with the member's wholesaler business",
        ["commerce.SalesTerritoryCounties"] = "Deleted with the sales territory",
        ["commerce.SalesTerritoryAssignments"] = "Deleted for the departing salesperson or wholesaler",
        ["commerce.SalesTerritoryAssignmentAudits"] = "Deleted for the departing salesperson, actor, or wholesaler",
        ["commerce.TradeLocations"] = "Primary salesperson cleared when rep departs; deleted with wholesaler business",
        ["commerce.SalespersonLocationAssignments"] = "Deleted for the departing salesperson or wholesaler",
        ["commerce.LocationVisits"] = "Deleted for the departing salesperson or wholesaler business",
        ["commerce.BusinessChanges"] = "Deleted with the member and their business",
        ["commerce.Businesses"] = "Deleted",
        ["commerce.MemberRoles"] = "Deleted",
        ["commerce.OutgoingAlerts"] = "Delivered within a minute",
        ["exchanges.ClaimPhotos"] = "Deleted",
        ["exchanges.ClaimQuestions"] = "Stay with the claim. Moderators wrote them",
        ["exchanges.ClaimStatements"] = "Stay without what they wrote",
        ["exchanges.Claims"] = "Stay for 6 years after they closed. Without what they asked for, unless it was agreed",
        ["exchanges.Exchanges"] = "Stay without the reason that they gave, and without where it was handed over",
        ["exchanges.Messages"] = "Stay without what they wrote, except agreed terms",
        ["exchanges.OutgoingAlerts"] = "Delivered within a minute",
        ["exchanges.PayoutAccounts"] = "Deleted once Stripe closed the account, which needs it to be empty",
        ["exchanges.Refunds"] = "Stay with the exchange. They name nobody",
        ["exchanges.Requests"] = "Stay without what they wrote",
        ["exchanges.Reviews"] = "Stay",
        ["members.Blocks"] = "Deleted, of and by the member",
        ["members.Departures"] = "Deleted a day later. Holds only IDs",
        ["members.EvidencePictures"] = "Deleted",
        ["members.EvidenceViews"] = "Stay. Hold only IDs",
        ["members.Members"] = "Deleted",
        ["members.OutgoingAlerts"] = "Delivered within a minute",
        ["members.Suspensions"] = "Stay for 6 years after they left",
        ["members.Verifications"] = "Deleted",
        ["members.Vouches"] = "Deleted, given and received",
        ["moderation.CaseEvents"] = "Stay with the case",
        ["moderation.Cases"] = "Stay for 6 years after the decision",
        ["moderation.ConversationAccesses"] = "Stay. Hold only IDs",
        ["moderation.OutgoingAlerts"] = "Delivered within a minute",
        ["moderation.Reports"] = "Stay with the case",
        ["ordering.BuyerAccounts"] = "Deleted, as seller or buyer",
        ["ordering.CreditSettings"] = "Deleted",
        ["ordering.CartLines"] = "Deleted with the cart, and with the seller of the product",
        ["ordering.Carts"] = "Deleted",
        ["ordering.Orders"] = "Stay for 6 years after the buyer or the seller left, as tax law asks",
        ["ordering.OrderLines"] = "Stay with the order",
        ["ordering.OrderSteps"] = "Stay with the order",
        ["ordering.OrderVats"] = "Stay with the order",
        ["ordering.Invoices"] = "Stay with the order",
        ["ordering.Payments"] = "Stay with the order",
        ["ordering.CreditNotes"] = "Stay with the order",
        ["ordering.CreditNoteVats"] = "Stay with the order",
        ["ordering.Disputes"] = "Stay with the order",
        ["ordering.DisputeMessages"] = "Stay with the order",
        ["ordering.Withdrawals"] = "Stay with the order",
        ["ordering.DocumentEmails"] = "Sent within a day, or given up",
        ["ordering.OutgoingAlerts"] = "Deleted for the recipient",
        ["ordering.Ratings"] = "About them deleted. What they wrote stays with the order, without a name",
        ["ordering.SavedAddresses"] = "Deleted",
        ["ordering.SellerLedgers"] = "Deleted. Holds only the last numbers",
        ["security.RefusedRequests"] = "Stay. Hold only IDs",
        ["sharing.Interests"] = "Deleted for the seeker or with the listing",
        ["sharing.Listings"] = "Deleted",
        ["sharing.OutgoingAlerts"] = "Delivered within a minute",
        ["sharing.Photos"] = "Deleted with the listing",
        ["sharing.ProjectReviews"] = "Kept with the project",
        ["sharing.Projects"] = "Empty projects deleted, remaining open projects hidden and cancelled",
        ["sharing.VolunteerCommitments"] = "Notes cleared and upcoming commitments released"
    };

    [Fact]
    public async Task Should_HaveDecidedAboutEveryTable() =>
        Assert.Equal(Tables.Keys.Order(StringComparer.Ordinal), (await TablesAsync()).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_LeaveNothingPersonal_And_KeepWhatOthersNeed(bool isSharer)
    {
        (string account, string name, HttpClient leaving, HttpClient other) =
            isSharer ? ("alice", "Ally", Alice, Bob) : ("bob", "Bobby", Bob, Alice);
        await SetAreaAsync(leaving, "Cobh, Co. Cork");
        await SendEvidenceAsync(leaving);
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(leaving, $"Come to {Secret}"));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(other, "Thanks, see you there"));
        await ProposeAsync(leaving, $"Tea at {Secret}");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(leaving.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/handover-plans/{Guid.NewGuid()}",
            new { method = "Meet", day = "2026-07-02", time = "18:30", place = Secret })));
        await HandOverAsync();
        await ReturnAsync(Alice);
        await ReviewAsync(leaving, 4, "Easy to deal with");
        await ReviewAsync(other, 2, "Rather late");
        Guid leavingId = await MemberIdAsync(leaving), otherId = await MemberIdAsync(other);
        await WithAsync<CommerceDbContext, int>(db =>
        {
            var business = new Business
            {
                Id = Guid.NewGuid(), OwnerMemberId = leavingId, Name = $"Farm {Secret}",
                ContactEmail = "owner@example.ie", IsNotVatRegistered = true, AddressLine1 = Secret,
                Place = "Cobh, Co. Cork", IsComplete = true, CreatedAtUtc = Clock.GetUtcNow(), UpdatedAtUtc = Clock.GetUtcNow()
            };
            db.MemberRoles.Add(new MemberRole
            {
                MemberId = leavingId, Role = CommerceRole.Wholesaler, IsDefault = true, AddedAtUtc = Clock.GetUtcNow()
            });
            db.Businesses.Add(business);
            db.BusinessChanges.Add(new BusinessChange
            {
                Id = Guid.NewGuid(), BusinessId = business.Id, ChangedByMemberId = leavingId,
                ChangedAtUtc = Clock.GetUtcNow(), ChangedFields = "Created", Name = business.Name,
                ContactEmail = business.ContactEmail, IsNotVatRegistered = true, AddressLine1 = business.AddressLine1,
                Place = business.Place, IsComplete = true
            });
            Business affiliationBusiness = business;
            Guid wholesalerId = leavingId, salespersonId = otherId;
            if (!isSharer)
            {
                affiliationBusiness = new Business
                {
                    Id = Guid.NewGuid(), OwnerMemberId = otherId, Name = "Kept Wholesale",
                    ContactEmail = "kept@example.ie", IsNotVatRegistered = true, AddressLine1 = "1 Main Street",
                    Place = "Cork", IsComplete = true, CreatedAtUtc = Clock.GetUtcNow(), UpdatedAtUtc = Clock.GetUtcNow()
                };
                db.Businesses.Add(affiliationBusiness);
                wholesalerId = otherId;
                salespersonId = leavingId;
            }
            db.Affiliations.Add(new Affiliation
            {
                Id = Guid.NewGuid(), BusinessId = affiliationBusiness.Id,
                WholesalerMemberId = wholesalerId, SalespersonMemberId = salespersonId,
                Status = AffiliationStatus.Accepted, Note = $"Rep note {Secret}",
                RequestedAtUtc = Clock.GetUtcNow(), DecidedAtUtc = Clock.GetUtcNow()
            });
            return db.SaveChangesAsync();
        });
        Guid deferredId = Guid.NewGuid();
        await WithAsync<AlertsDbContext, int>(db =>
        {
            db.EmailQueue.Add(new QueuedAlertEmail
            {
                Id = deferredId, AlertId = Guid.NewGuid(), MemberId = otherId, ActorId = leavingId,
                SubjectId = RequestId, Kind = AlertKind.MessageReceived, Title = "Ladder",
                CreatedAtUtc = Clock.GetUtcNow(), DueAtUtc = Clock.GetUtcNow().AddDays(1)
            });
            db.EmailPreferences.Add(new AlertEmailPreference
            {
                MemberId = leavingId, RequestsAndMessages = false, UpdatedAtUtc = Clock.GetUtcNow()
            });
            return db.SaveChangesAsync();
        });
        await WithAsync<MembersDbContext, int>(db =>
        {
            db.Vouches.Add(new Vouch { AuthorId = leavingId, SubjectId = otherId, CreatedAtUtc = Clock.GetUtcNow() });
            db.Vouches.Add(new Vouch { AuthorId = otherId, SubjectId = leavingId, CreatedAtUtc = Clock.GetUtcNow() });
            db.Blocks.Add(new Block { BlockerId = leavingId, BlockedId = otherId, CreatedAtUtc = Clock.GetUtcNow() });
            db.Blocks.Add(new Block { BlockerId = otherId, BlockedId = leavingId, CreatedAtUtc = Clock.GetUtcNow() });
            return db.SaveChangesAsync();
        });
        using var draft = await leaving.PostAsJsonAsync(CatalogueTests.Path, CatalogueTests.Draft(Secret));
        draft.EnsureSuccessStatusCode();
        using var settings = await leaving.PutAsJsonAsync("/api/v1/catalogue/me/delivery",
            new { version = Guid.Empty, collection = true, fees = new Dictionary<string, decimal> { ["Donegal"] = 5m } });
        settings.EnsureSuccessStatusCode();
        Assert.NotEmpty(await FindAsync(name));
        Assert.NotEmpty(await FindAsync(Secret));

        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync(account));
        await FinishAsync(account);

        Assert.Equal([account], SignInServer.Deleted);
        Assert.Empty(await FindAsync(name));
        Assert.Empty(await FindAsync(Secret));
        Assert.Empty(await FindAsync("Cobh"));
        if (!isSharer)
            Assert.Empty(await FindAsync("Painting"));
        Assert.True(await WithAsync<AlertsDbContext, bool>(db => db.EmailQueue.AnyAsync(
            mail => mail.Id == deferredId && mail.MemberId == otherId && mail.ActorId == null)));
        // Nothing that is linked to them stays, except in the tables where that was decided.
        Assert.Equal(
            ["exchanges.Exchanges", "exchanges.Messages", "exchanges.Requests", "exchanges.Reviews", "members.Departures"],
            await FindIdAsync(leavingId));
        Assert.Equal(isSharer ? 0 : 1, await WithAsync<SharingDbContext, int>(db => db.Photos.CountAsync()));

        JsonElement request = await RequestAsync(other);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("memberName").ValueKind);
        Assert.Equal(JsonValueKind.Null, request.GetProperty("memberId").ValueKind);
        JsonElement exchange = await ExchangeAsync(other);
        Assert.Equal("Completed", exchange.GetProperty("status").GetString());
        Assert.Equal("Eggs", exchange.GetProperty("agreed").GetProperty("inReturn").GetString());
        Assert.Equal("Easy to deal with", exchange.GetProperty("theirReview").GetProperty("comment").GetString());
        Assert.Equal("Rather late", exchange.GetProperty("yourReview").GetProperty("comment").GetString());
        JsonElement[] messages = Messages(exchange);
        Assert.Equal(4, messages.Length);
        Assert.Single(messages, message => message.GetProperty("text").GetString() == "Thanks, see you there");
        Assert.Equal(2, messages.Count(message => message.GetProperty("isDeleted").GetBoolean()));

        JsonElement reviews = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/members/{otherId}/reviews");
        Assert.Equal(4, reviews.GetProperty("summary").GetProperty("average").GetDouble());
        JsonElement review = Assert.Single(reviews.GetProperty("reviews").EnumerateArray());
        Assert.Equal("Easy to deal with", review.GetProperty("comment").GetString());
        Assert.Equal(JsonValueKind.Null, review.GetProperty("authorName").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/members/{leavingId}")));
        Assert.All(await AlertsAsync(other), alert => Assert.Null(Read(alert).Item4));
    }

    [Theory]
    [InlineData("Arranging")]
    [InlineData("Agreed")]
    [InlineData("OnLoan")]
    public async Task Should_ChangeNothing_When_SomethingIsUnfinished(string status)
    {
        Guid open = Guid.NewGuid();
        await AskAsync(Carol, open);
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        if (status == "Agreed")
            await AgreeOnAsync("Eggs");
        else if (status == "OnLoan")
            await HandOverAsync();

        foreach (string account in new[] { "alice", "bob" })
            Assert.Equal(HttpStatusCode.Conflict, await DeleteAsync(account));
        Clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(500);

        Assert.Empty(SignInServer.Deleted);
        Assert.Equal(status, await ExchangeStatusAsync());
        Assert.Contains(await RequestsAsync(Carol), request => request.GetProperty("id").GetGuid() == open);
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Alice, "I am still here"));
        Assert.Equal(0, await WithAsync<MembersDbContext, int>(db => db.Departures.CountAsync()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_WaitForAClaimToClose_And_ThenDeleteWhatTheMemberSaidInIt(bool isSharer)
    {
        (string account, HttpClient leaving, HttpClient other) = isSharer ? ("alice", Alice, Bob) : ("bob", Bob, Alice);
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await HandOverAsync();
        await ReturnAsync(Alice);
        var claim = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await SayAsync(Alice, $"exchanges/{RequestId}/claims/{claim}"));
        Assert.Equal(HttpStatusCode.NoContent, await SayAsync(Bob, $"claims/{claim}/statements/{Guid.NewGuid()}"));
        foreach (string either in new[] { "alice", "bob" })
            Assert.Equal(HttpStatusCode.Conflict, await DeleteAsync(either));

        Guid wantedId = (await ClaimAsync()).GetProperty("wantedId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"/api/v1/claims/{claim}/acceptance", new { wantedId })));
        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync(account));
        await FinishAsync(account);

        JsonElement left = await ClaimAsync();
        Assert.Equal("Settled", left.GetProperty("status").GetString());
        Assert.Equal("Mend it", left.GetProperty("wanted").GetString());
        Assert.Equal(JsonValueKind.Null, left.GetProperty("memberName").ValueKind);
        Assert.Collection(
            left.GetProperty("statements").EnumerateArray().OrderByDescending(said => said.GetProperty("isYours").GetBoolean()),
            kept =>
            {
                Assert.Equal(Secret, kept.GetProperty("text").GetString());
                Assert.Single(kept.GetProperty("photoIds").EnumerateArray());
            },
            erased =>
            {
                Assert.True(erased.GetProperty("isDeleted").GetBoolean());
                Assert.Equal("", erased.GetProperty("text").GetString());
                Assert.Empty(erased.GetProperty("photoIds").EnumerateArray());
            });
        Assert.Equal(1, await WithAsync<ExchangesDbContext, int>(db => db.ClaimPhotos.CountAsync()));

        Task<JsonElement> ClaimAsync() => other.GetFromJsonAsync<JsonElement>($"/api/v1/claims/{claim}");

        static async Task<HttpStatusCode> SayAsync(HttpClient client, string address)
        {
            using var bitmap = new SKBitmap(20, 10);
            using SKData photo = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var form = new MultipartFormDataContent
            {
                { new StringContent("Damaged"), "kind" },
                { new StringContent(Secret), "text" },
                { new StringContent("Mend it"), "wanted" },
                { new ByteArrayContent(photo.ToArray()), "photos", "photo.png" }
            };
            return await StatusOfAsync(client.PutAsync("/api/v1/" + address, form));
        }
    }

    [Fact]
    public async Task Should_WithdrawOpenRequests_And_RefuseEverythingAtOnce()
    {
        await AskAsync(Bob);
        await AskAsync(Carol, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("bob"));

        Assert.Equal(("MemberUnavailable", RequestId, "Ladder", null), Read((await AlertsAsync(Alice))[0]));
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(Alice, accept: true));

        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("alice"));

        (string? kind, _, string? title, string? actor) = Read((await AlertsAsync(Carol))[0]);
        Assert.Equal(("ListingRemoved", "Ladder", null), (kind, title, actor));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync(Carol));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(Bob));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Bob.PutAsJsonAsync("/api/v1/members/me/area", new { place = "Cork" })));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(SaveListingAsync("", id: Guid.NewGuid())));
        Assert.Empty(SignInServer.Deleted);
        await FinishAsync("alice", "bob");
    }

    [Theory]
    [InlineData("sharing.Listings")]
    [InlineData("commerce.Businesses")]
    [InlineData("exchanges.Messages")]
    [InlineData("alerts.Alerts")]
    [InlineData("members.Verifications")]
    [InlineData(null)]
    public async Task Should_TryAgain_When_AStepFails(string? table)
    {
        await SendEvidenceAsync(Alice);
        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("alice"));
        SignInServer.IsUnreachable = table is null;
        if (table is not null)
            await ExecuteAsync($"EXEC sp_rename '{table}', 'Broken'");

        Clock.Advance(TimeSpan.FromMinutes(2));
        await Task.Delay(1000);

        Assert.Empty(SignInServer.Deleted);
        Assert.Equal(1, await WithAsync<MembersDbContext, int>(db => db.Departures.CountAsync(departure => departure.FinishedAtUtc == null)));

        SignInServer.IsUnreachable = false;
        if (table is not null)
            await ExecuteAsync($"EXEC sp_rename '{table.Split('.')[0]}.Broken', '{table.Split('.')[1]}'");
        await FinishAsync("alice");
        Assert.Equal(["alice"], SignInServer.Deleted);
        Assert.Empty(await FindAsync("Ally"));
    }

    [Fact]
    public async Task Should_LetOnlyOneCount_When_ARequestIsAcceptedAtTheSameMoment()
    {
        await AskAsync(Bob);

        Task<HttpStatusCode> accepting = AnswerAsync(Alice, accept: true), leaving = DeleteAsync("bob");
        await Task.WhenAll(accepting, leaving);

        Assert.Contains((await accepting, await leaving), new[]
        {
            (HttpStatusCode.NoContent, HttpStatusCode.Conflict), (HttpStatusCode.Conflict, HttpStatusCode.Accepted)
        });
        Assert.Equal(
            await accepting == HttpStatusCode.NoContent ? 1 : 0, await WithAsync<ExchangesDbContext, int>(db => db.Exchanges.CountAsync()));
    }

    [Fact]
    public async Task Should_CloseARequest_When_ItArrivesAfterTheMemberLeft()
    {
        Guid alice = await MemberIdAsync(Alice), carol = await MemberIdAsync(Carol);
        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("alice"));
        DateTimeOffset now = Clock.GetUtcNow();
        // It passed every check before the member left, and is saved only now.
        Assert.True(await WithAsync<Requests, bool>(requests => requests.SendAsync(
            new ListingRequest
            {
                Id = RequestId, ListingId = ListingId, ListingKind = ListingKind.Item, ListingTitle = "Ladder", SharerId = alice,
                SeekerId = carol, Purpose = "Painting", Timing = "Saturday", CreatedAtUtc = now, ExpiresAtUtc = now.AddDays(7)
            },
            CancellationToken.None)));

        await FinishAsync("alice");

        Assert.Equal("MemberUnavailable", (await RequestAsync(Carol)).GetProperty("status").GetString());
        Assert.Equal(("MemberUnavailable", RequestId, "Ladder", null), Read(Assert.Single(await AlertsAsync(Carol))));
        Assert.Empty(await FindIdAsync(alice, "alerts.Alerts", "MemberId"));
    }

    [Fact]
    public async Task Should_DeleteOnce_When_ConfirmedTwice()
    {
        HttpStatusCode[] answers = await Task.WhenAll(DeleteAsync("alice"), DeleteAsync("alice"));
        Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.Accepted], answers);
        await FinishAsync("alice");
        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("alice"));
        Assert.Equal(["alice"], SignInServer.Deleted);
    }

    [Theory]
    [InlineData(4, "", HttpStatusCode.Accepted)]
    [InlineData(6, "", HttpStatusCode.Unauthorized)]
    [InlineData(null, "", HttpStatusCode.Unauthorized)]
    [InlineData(1, "Moderator", HttpStatusCode.Forbidden)]
    [InlineData(1, "SysAdmin", HttpStatusCode.Forbidden)]
    public async Task Should_WantAFreshSignInByAnOrdinaryMember(int? minutes, string roles, HttpStatusCode expected)
    {
        Assert.Equal(expected, await DeleteAsync("alice", minutes, roles));
        Assert.Equal(
            expected == HttpStatusCode.Accepted ? 1 : 0, await WithAsync<MembersDbContext, int>(db => db.Departures.CountAsync()));
    }

    [Fact]
    public async Task Should_KeepMessagesForTheModerator_UntilTheReportIsDecided()
    {
        HttpClient moderator = SignInAs("mod", "Moderator");
        await AskAsync(Bob);
        await AnswerAsync(Alice, accept: true);
        await WriteAsync(Bob, $"Meet me at {Secret}");
        await CloseAsync(Alice, "Not like this");
        using HttpResponseMessage report = await Alice.PutAsJsonAsync(
            $"/api/v1/reports/{Guid.NewGuid()}",
            new { subjectType = "Conversation", subjectId = RequestId, reason = "Unsafe", details = "Rude" });
        Guid id = (await report.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caseId").GetGuid();

        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("bob"));
        await FinishAsync("bob");

        Assert.Equal(["bob"], SignInServer.Deleted);
        JsonElement hidden = Assert.Single(Messages(await ExchangeAsync(Alice)));
        Assert.True(hidden.GetProperty("isDeleted").GetBoolean());
        Assert.Equal("", hidden.GetProperty("text").GetString());
        JsonElement read = Assert.Single(await ReadAsync());
        Assert.Contains(Secret, read.GetProperty("text").GetString());
        Assert.False(read.GetProperty("isDeleted").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(moderator.PostAsJsonAsync(
            $"/api/v1/moderation/cases/{id}/closing", new { outcome = "Warned", note = "Be kind", reportCount = 1 })));

        await WaitForAsync(async () => (await FindAsync(Secret)).Length == 0);
        // The warning has nobody to go to.
        Assert.Equal(["ReportUpheld"], await WithAsync<AlertsDbContext, List<string>>(
            db => db.Alerts.Where(alert => alert.SubjectId == id).Select(alert => alert.Kind.ToString()).ToListAsync()));

        async Task<JsonElement[]> ReadAsync()
        {
            using HttpResponseMessage response = await moderator.PostAsync($"/api/v1/moderation/cases/{id}/conversation", null);
            return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()];
        }
    }

    [Fact]
    public async Task Should_LetASuspendedMemberLeave_And_KeepTheRecord()
    {
        HttpClient administrator = SignInAs("root", "SysAdmin");
        Guid alice = await MemberIdAsync(Alice);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(administrator.PutAsJsonAsync(
            $"/api/v1/suspensions/{Guid.NewGuid()}", new { memberId = alice, reason = "You sold a drill" })));

        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("alice"));
        await FinishAsync("alice");

        JsonElement history = await administrator.GetFromJsonAsync<JsonElement>($"/api/v1/members/{alice}/suspensions");
        Assert.Equal(JsonValueKind.Null, history.GetProperty("memberName").ValueKind);
        JsonElement suspension = Assert.Single(history.GetProperty("suspensions").EnumerateArray());
        Assert.Equal("You sold a drill", suspension.GetProperty("reason").GetString());
        Assert.NotEqual(JsonValueKind.Null, suspension.GetProperty("endedAtUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, suspension.GetProperty("endedBy").ValueKind);
        Assert.Empty((await administrator.GetFromJsonAsync<JsonElement>("/api/v1/suspensions")).GetProperty("running").EnumerateArray());

        Clock.Advance(TimeSpan.FromDays((6 * 365) + 3));
        await WaitForAsync(async () => await StatusOfAsync(administrator.GetAsync($"/api/v1/members/{alice}/suspensions")) == HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Should_StartAfresh_When_SomeoneJoinsAgain()
    {
        Guid before = await MemberIdAsync(Alice);
        await DeleteAsync("alice");
        await FinishAsync("alice");

        // An access token outlives the account for a while, and mustn't bring the profile back.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ally" })));
        HttpClient again = await SignInAsync("alice-2", "Ally");
        Assert.NotEqual(before, await MemberIdAsync(again));
        Assert.Empty(await RequestsAsync(again));

        Clock.Advance(TimeSpan.FromDays(1));
        await WaitForAsync(async () => (await WithAsync<MembersDbContext, int>(db => db.Departures.CountAsync())) == 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_FinishTheCheck_When_ItWasInterrupted(bool isUnfinished)
    {
        await AskAsync(Bob);
        if (isUnfinished)
            await AnswerAsync(Alice, accept: true);
        Guid alice = await MemberIdAsync(Alice);
        await WithAsync<MembersDbContext, int>(db =>
        {
            db.Departures.Add(new Departure { AccountId = "alice", MemberId = alice, StartedAtUtc = Clock.GetUtcNow() });
            return db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(SaveListingAsync("", id: Guid.NewGuid())));

        if (!isUnfinished)
            await FinishAsync("alice");
        else
            await WaitForAsync(async () => (await WithAsync<MembersDbContext, int>(db => db.Departures.CountAsync())) == 0);

        Assert.Equal(isUnfinished ? 0 : 1, SignInServer.Deleted.Count);
        Assert.Equal(isUnfinished, await StatusOfAsync(SaveListingAsync("", id: Guid.NewGuid())) != HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Should_PauseHideImmediately_EnforceBlockers_WarnAt14Days_AndDeleteAt90Days()
    {
        Guid carolRequest = Guid.NewGuid();
        await AskAsync(Bob);
        await AskAsync(Carol, carolRequest);
        await AnswerAsync(Alice, accept: true);

        // Cannot pause with an unfinished exchange, or without fresh sign-in, or as staff.
        Assert.Equal(HttpStatusCode.Conflict, await PauseAsync("alice"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PauseAsync("alice", minutesSinceSignIn: 6));
        Assert.Equal(HttpStatusCode.Forbidden, await PauseAsync("alice", roles: "Moderator"));

        // Close the exchange; now pause succeeds and hides profile, listing, and business.
        Guid aliceId = await MemberIdAsync(Alice);
        await WithAsync<CommerceDbContext, int>(db =>
        {
            db.MemberRoles.Add(new MemberRole
            {
                MemberId = aliceId, Role = CommerceRole.Wholesaler, IsDefault = true, AddedAtUtc = Clock.GetUtcNow()
            });
            db.Businesses.Add(new Business
            {
                Id = Guid.NewGuid(), OwnerMemberId = aliceId, Name = "Paused Foods",
                ContactEmail = "paused@example.ie", IsNotVatRegistered = true, AddressLine1 = "1 Quay",
                Place = "Cork", IsComplete = true, CreatedAtUtc = Clock.GetUtcNow(), UpdatedAtUtc = Clock.GetUtcNow()
            });
            return db.SaveChangesAsync();
        });
        await CloseAsync(Alice, "Taking a break");

        DateTimeOffset pausedAt = Clock.GetUtcNow();
        Assert.Equal(HttpStatusCode.Accepted, await PauseAsync("alice"));

        // Unaccepted request is withdrawn, listing & profile hidden, mutations refused, standing reports paused.
        Assert.Equal(("ListingRemoved", carolRequest, "Ladder", null), Read((await AlertsAsync(Carol))[0]));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/members/{aliceId}")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(SaveListingAsync("", id: Guid.NewGuid())));
        Assert.True(await WithAsync<CommerceDbContext, bool>(db => db.Businesses.Where(b => b.OwnerMemberId == aliceId).Select(b => b.IsHidden).SingleAsync()));

        JsonElement standing = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension");
        DateTimeOffset deleteAt = standing.GetProperty("paused").GetProperty("deleteAtUtc").GetDateTimeOffset();
        Assert.InRange((deleteAt - pausedAt).TotalDays, 89.9, 90.1);

        // The setup queued exchange emails for other members. Deliver them before observing the warning.
        await WithAsync<AlertEmailDispatcher, int>(async dispatcher =>
        {
            await dispatcher.SendWaitingAsync(CancellationToken.None);
            return 0;
        });
        Assert.False(await WithAsync<AlertsDbContext, bool>(db => db.EmailQueue.AnyAsync()));
        EmailSender.Sent.Clear();

        // We invoke the job ourselves at each checkpoint. AdjustTime changes the date without also
        // starting a second copy of the job or the email dispatcher on their one-minute timers.

        // Day 75: no warning yet and not deleted.
        Clock.AdjustTime(deleteAt.AddDays(-15));
        await RunDepartureJobAsync();
        Assert.Empty(EmailSender.Sent);
        Assert.Empty(SignInServer.Deleted);

        // Day 76 with transient SMTP failure: warning is not marked sent.
        Clock.AdjustTime(deleteAt.AddDays(-14));
        EmailSender.IsFailing = true;
        await RunDepartureJobAsync();
        Assert.Empty(EmailSender.Sent);

        Assert.Null(await WithAsync<MembersDbContext, DateTimeOffset?>(db =>
            db.Departures.Where(d => d.MemberId == aliceId).Select(d => d.WarningSentAtUtc).SingleAsync()));

        // Next attempt waits for its time, succeeds once and never duplicates.
        EmailSender.IsFailing = false;
        await RunDepartureJobAsync();
        Assert.Empty(EmailSender.Sent);
        Clock.AdjustTime(Clock.GetUtcNow().AddMinutes(5));
        await RunDepartureJobAsync();
        var warning = Assert.Single(EmailSender.Sent);
        Assert.Equal("alice@example.com", warning.To);
        Assert.Contains("Reopen", warning.Body);
        Clock.AdjustTime(deleteAt.AddDays(-10));
        await RunDepartureJobAsync();
        Assert.Single(EmailSender.Sent);
        Assert.Empty(SignInServer.Deleted);

        // Day 90: permanently deleted by the background job.
        Clock.Advance(TimeSpan.FromDays(10));
        await FinishAsync("alice");
        Assert.Equal(["alice"], SignInServer.Deleted);
        Assert.Empty(await FindAsync("Ally"));
    }

    [Fact]
    public async Task Should_WarnOnce_When_TwoCopiesOfTheApiReadTheSamePause()
    {
        await PauseUntilWarningAsync("alice");
        int copies = 0;
        var bothHaveRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The address is looked up after the pauses were read and before anything is sent.
        SignInServer.WhileLookingUp = () =>
        {
            if (Interlocked.Increment(ref copies) == 2)
                bothHaveRead.SetResult();
            return bothHaveRead.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };

        await Task.WhenAll(RunDepartureJobAsync(), RunDepartureJobAsync());

        Assert.Equal("alice@example.com", Assert.Single(EmailSender.Sent).To);
    }

    [Fact]
    public async Task Should_NotWarnAgain_When_TheApiStopsHalfway()
    {
        await PauseUntilWarningAsync("alice", "bob");
        using var stop = new CancellationTokenSource();
        EmailSender.WhileSending = stop.CancelAsync;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunDepartureJobAsync(stop.Token));
        EmailSender.WhileSending = null;
        Clock.AdjustTime(Clock.GetUtcNow().AddHours(1));
        await RunDepartureJobAsync();

        Assert.Equal(["alice@example.com", "bob@example.com"], EmailSender.Sent.Select(email => email.To).Order());
    }

    [Fact]
    public async Task Should_KeepAWarningFromOtherCopies_When_TheEmailsBeforeItTookLong()
    {
        await PauseUntilWarningAsync("alice", "bob");
        EmailSender.WhileSending = () =>
        {
            Clock.AdjustTime(Clock.GetUtcNow().AddMinutes(10));
            EmailSender.WhileSending = () =>
            {
                EmailSender.WhileSending = null;
                return RunDepartureJobAsync(); // another copy, while the second email is on its way
            };
            return Task.CompletedTask;
        };

        await RunDepartureJobAsync();

        Assert.Equal(["alice@example.com", "bob@example.com"], EmailSender.Sent.Select(email => email.To).Order());
    }

    [Fact]
    public async Task Should_NotWarn_When_TheMemberReopensMeanwhile()
    {
        await PauseUntilWarningAsync("alice");
        SignInServer.WhileLookingUp = async () =>
        {
            SignInServer.WhileLookingUp = null;
            Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync("/api/v1/members/me/reopen", null)));
        };

        await RunDepartureJobAsync();

        Assert.Empty(EmailSender.Sent);
    }

    /// <summary>Pauses these accounts, and moves the clock to when they are warned.</summary>
    private async Task PauseUntilWarningAsync(params string[] accounts)
    {
        foreach (string account in accounts)
            Assert.Equal(HttpStatusCode.Accepted, await PauseAsync(account));
        EmailSender.Sent.Clear();
        // This doesn't start the API's own jobs.
        Clock.AdjustTime(Clock.GetUtcNow().AddDays(80));
    }

    [Fact]
    public async Task Should_ReopenPausedAccount_RestoreVisibility_AndKeepSuspensionIfSuspended()
    {
        Guid aliceId = await MemberIdAsync(Alice);
        await WithAsync<CommerceDbContext, int>(db =>
        {
            db.MemberRoles.Add(new MemberRole
            {
                MemberId = aliceId, Role = CommerceRole.Wholesaler, IsDefault = true, AddedAtUtc = Clock.GetUtcNow()
            });
            db.Businesses.Add(new Business
            {
                Id = Guid.NewGuid(), OwnerMemberId = aliceId, Name = "Reopen Foods",
                ContactEmail = "reopen@example.ie", IsNotVatRegistered = true, AddressLine1 = "1 Quay",
                Place = "Cork", IsComplete = true, CreatedAtUtc = Clock.GetUtcNow(), UpdatedAtUtc = Clock.GetUtcNow()
            });
            return db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Accepted, await PauseAsync("alice"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync("/api/v1/members/me/reopen", null)));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Alice.PostAsync("/api/v1/members/me/reopen", null)));

        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Carol.GetAsync($"/api/v1/members/{aliceId}")));
        Assert.False(await WithAsync<CommerceDbContext, bool>(db => db.Businesses.Where(b => b.OwnerMemberId == aliceId).Select(b => b.IsHidden).SingleAsync()));
        Assert.Equal(JsonValueKind.Null, (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/members/me/suspension")).GetProperty("paused").ValueKind);

        // Advancing past 90 days must not warn or delete.
        Clock.Advance(TimeSpan.FromDays(95));
        await RunDepartureJobAsync();
        Assert.Empty(EmailSender.Sent);
        Assert.Empty(SignInServer.Deleted);

        // Suspended member who pauses and reopens stays hidden under suspension.
        HttpClient admin = SignInAs("root", "SysAdmin");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PutAsJsonAsync(
            $"/api/v1/suspensions/{Guid.NewGuid()}", new { memberId = aliceId, reason = "Suspended" })));
        Assert.Equal(HttpStatusCode.Accepted, await PauseAsync("alice"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync("/api/v1/members/me/reopen", null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"/api/v1/listings/{ListingId}")));
        Assert.True(await WithAsync<CommerceDbContext, bool>(db => db.Businesses.Where(b => b.OwnerMemberId == aliceId).Select(b => b.IsHidden).SingleAsync()));
    }

    [Fact]
    public async Task Should_ConvertPausedAccountToImmediateDeletion()
    {
        Assert.Equal(HttpStatusCode.Accepted, await PauseAsync("alice"));
        Assert.Equal(HttpStatusCode.Accepted, await DeleteAsync("alice"));
        Assert.Equal(HttpStatusCode.Conflict, await PauseAsync("alice")); // cannot pause once deletion started

        Clock.Advance(TimeSpan.FromMinutes(2));
        await FinishAsync("alice");
        Assert.Equal(["alice"], SignInServer.Deleted);
    }

    private Task<HttpStatusCode> PauseAsync(string account, int? minutesSinceSignIn = 1, string roles = "")
    {
        string signedInAt = minutesSinceSignIn is { } minutes
            ? "|" + Clock.GetUtcNow().AddMinutes(-minutes).ToUnixTimeSeconds()
            : "";
        HttpClient client = OpenVisitor();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{account}|api|{roles}|{account}{signedInAt}");
        return StatusOfAsync(client.PostAsync("/api/v1/members/me/pause", null));
    }

    private Task RunDepartureJobAsync(CancellationToken cancellationToken = default) =>
        WithAsync<DepartureHousekeeping, int>(async housekeeping =>
        {
            await housekeeping.KeepTimeAsync(cancellationToken);
            return 0;
        });

    private Task<HttpStatusCode> DeleteAsync(string account, int? minutesSinceSignIn = 1, string roles = "")
    {
        string signedInAt = minutesSinceSignIn is { } minutes
            ? "|" + Clock.GetUtcNow().AddMinutes(-minutes).ToUnixTimeSeconds()
            : "";
        HttpClient client = OpenVisitor();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName, $"{account}|api|{roles}|{account}{signedInAt}");
        return StatusOfAsync(client.DeleteAsync("/api/v1/members/me"));
    }

    /// <summary>Lets the job delete everything.</summary>
    private Task FinishAsync(params string[] accounts) => WaitForAsync(() => WithAsync<MembersDbContext, bool>(
        async db => await db.Departures.CountAsync(departure => accounts.Contains(departure.AccountId) && departure.FinishedAtUtc != null)
                    == accounts.Length));

    private Task<HttpStatusCode> ReviewAsync(HttpClient client, int rating, string comment) =>
        StatusOfAsync(client.PutAsJsonAsync($"/api/v1/exchanges/{RequestId}/review", new { rating, comment }));

    private static async Task SendEvidenceAsync(HttpClient client)
    {
        using var bitmap = new SKBitmap(20, 10);
        using SKData photo = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Identity"), "kind" },
            { new StringContent("Someone Real"), "fullName" },
            { new ByteArrayContent(photo.ToArray()), "photos", "photo.png" }
        };
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            client.PutAsync($"/api/v1/members/me/verifications/{Guid.NewGuid()}", form)));
    }

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        // Answers with the profile that they already have.
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ignored" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<int> ExecuteAsync(string sql) => WithAsync<MembersDbContext, int>(db => db.Database.ExecuteSqlRawAsync(sql));

    private Task<List<string>> QueryAsync(string sql, params object[] values) =>
        WithAsync<MembersDbContext, List<string>>(db => db.Database.SqlQueryRaw<string>(sql, values).ToListAsync());

    private Task<List<string>> TablesAsync() => QueryAsync(
        "SELECT TABLE_SCHEMA + '.' + TABLE_NAME AS Value FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE' AND TABLE_NAME <> '__EFMigrationsHistory'");

    /// <returns>Every column of text in the whole database that contains it.</returns>
    private async Task<string[]> FindAsync(string text)
    {
        List<string> columns = await QueryAsync(
            """
            SELECT c.TABLE_SCHEMA + '.' + c.TABLE_NAME + '.' + c.COLUMN_NAME AS Value FROM INFORMATION_SCHEMA.COLUMNS c
            WHERE c.DATA_TYPE IN ('nvarchar', 'varchar', 'nchar', 'char')
            """);
        var found = new List<string>();
        foreach (string[] column in columns.Select(column => column.Split('.')))
            if ((await QueryAsync(
                    $"SELECT TOP 1 'x' AS Value FROM [{column[0]}].[{column[1]}] WHERE [{column[2]}] LIKE {{0}}", $"%{text}%")).Count > 0)
                found.Add(string.Join('.', column));
        return [.. found];
    }

    /// <returns>Every table that holds a member's ID.</returns>
    private async Task<string[]> FindIdAsync(Guid id, string? onlyTable = null, string? onlyColumn = null)
    {
        List<string> columns = await QueryAsync(
            """
            SELECT c.TABLE_SCHEMA + '.' + c.TABLE_NAME + '.' + c.COLUMN_NAME AS Value FROM INFORMATION_SCHEMA.COLUMNS c
            WHERE c.DATA_TYPE = 'uniqueidentifier'
            """);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string[] column in columns.Select(column => column.Split('.')))
        {
            string table = $"{column[0]}.{column[1]}";
            // Alerts to others name who did something, by ID only.
            if (table == "alerts.Alerts" && column[2] == "ActorId")
                continue;
            if ((onlyTable is null || (table == onlyTable && column[2] == onlyColumn)) &&
                (await QueryAsync($"SELECT TOP 1 'x' AS Value FROM [{column[0]}].[{column[1]}] WHERE [{column[2]}] = {{0}}", id)).Count > 0)
                found.Add(table);
        }

        return [.. found];
    }
}
