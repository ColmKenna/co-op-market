using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Moderation.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Members download a copy of everything that coop-market holds about them.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class DataExportTests(SqlServerFixture sqlServer) : BorrowedLadderTests(sqlServer)
{
    /// <summary>Every table. Before you add one, decide whether the copy holds what is in it, and test that.</summary>
    private static readonly Dictionary<string, string> Tables = new()
    {
        ["alerts.Alerts"] = "All",
        ["alerts.EmailPreferences"] = "All (or defaults when none were saved)",
        ["alerts.EmailQueue"] = "None. Transient delivery queue without email addresses",
        ["catalogue.DeliverySettings"] = "All delivery and collection settings",
        ["catalogue.DeliveryFees"] = "All delivery and collection settings",
        ["catalogue.RestockRequests"] = "Only the requests made by the member",
        ["catalogue.BuyingGroupMessages"] = "Only messages written by the member",
        ["catalogue.BuyingGroups"] = "Groups the member belongs to",
        ["catalogue.BuyingGroupMembers"] = "Only the member's own preferences and actions",
        ["catalogue.DismissedGroupSuggestions"] = "Buying group suggestions dismissed by the member",
        ["catalogue.BulkPurchaseRequests"] = "Summary for groups the member belongs to",
        ["catalogue.BulkPurchaseRequestTargets"] = "Requests sent to the member's business",
        ["catalogue.SellerGroupOffers"] = "Offers submitted by the member's business",
        ["catalogue.BuyingGroupOfferVotes"] = "Votes cast by the member on group offers",
        ["catalogue.BuyingGroupCommitments"] = "Only the member's own commitment and delivery address",
        ["catalogue.GroupOrders"] = "Consolidated orders for the member's group or business",
        ["catalogue.GroupOrderManifests"] = "Only the member's own delivery portion, or all portions for the winning seller",
        ["catalogue.CategoryVisits"] = "The member's category visit counts by buyer role",
        ["catalogue.Categories"] = "Shared taxonomy without member links",
        ["catalogue.ProductImages"] = "All images of the member’s products",
        ["catalogue.PriceTier"] = "Volume and role prices for the member’s products",
        ["catalogue.OutgoingAlerts"] = "Delivered into the alerts section",
        ["catalogue.ProductChanges"] = "Those the member made, for themselves or for a wholesaler",
        ["catalogue.Products"] = "All products of the member’s business",
        ["commerce.Affiliations"] = "All, as wholesaler or salesperson",
        ["commerce.MeetingRequests"] = "All, as salesperson or retailer",
        ["commerce.MeetingProductReferences"] = "All product references on the member's meeting requests",
        ["commerce.SalespersonCalendarEntries"] = "All blocked time and follow-up tasks created by the member",
        ["commerce.PostMeetingLogs"] = "All post-meeting logs recorded by the member",
        ["commerce.PostMeetingLogEdits"] = "All edit audit entries on the member's post-meeting logs",
        ["commerce.SalesOpportunities"] = "All pipeline opportunities owned by the member",
        ["commerce.SalesOpportunityTransitions"] = "All stage transition audit entries for the member's opportunities",
        ["commerce.ProductOutreachMessages"] = "All product outreach messages sent or received by the member",
        ["commerce.SalesCoachingNotes"] = "Private coaching notes authored by the member as wholesaler admin only",
        ["commerce.SalesTerritories"] = "All sales territories belonging to the member's wholesaler business",
        ["commerce.SalesTerritoryCounties"] = "Counties belonging to the member's sales territories",
        ["commerce.SalesTerritoryAssignments"] = "Territory assignments for the salesperson",
        ["commerce.SalesTerritoryAssignmentAudits"] = "None. Internal wholesaler assignment audit trail",
        ["commerce.TradeLocations"] = "All trade locations registered under the member's wholesaler business",
        ["commerce.SalespersonLocationAssignments"] = "Self-assigned locations for the salesperson",
        ["commerce.LocationVisits"] = "Field visits logged by the salesperson or at the wholesaler's locations",
        ["commerce.BusinessChanges"] = "All for the member's business",
        ["commerce.Businesses"] = "All for the member's business",
        ["commerce.MemberRoles"] = "All",
        ["commerce.OutgoingAlerts"] = "None. Delivered within a minute",
        ["exchanges.ClaimPhotos"] = "All, of both members of the loan",
        ["exchanges.ClaimQuestions"] = "All, without who asked",
        ["exchanges.ClaimStatements"] = "All, of both members of the loan",
        ["exchanges.Claims"] = "All, without who decided",
        ["exchanges.Exchanges"] = "All that the two members see",
        ["exchanges.Messages"] = "All, of both members, unless their author left",
        ["exchanges.OutgoingAlerts"] = "None. Delivered within a minute",
        ["exchanges.PayoutAccounts"] = "All, without when we ask Stripe about it",
        ["exchanges.Refunds"] = "All, without when we ask Stripe about it or which moderator dealt with it",
        ["exchanges.Requests"] = "All",
        ["exchanges.Reviews"] = "All, by and about the member",
        ["members.Blocks"] = "Whom the member blocked, but not who blocked them",
        ["members.Departures"] = "None. Someone who is leaving can't make a copy",
        ["members.EvidencePictures"] = "None. Deleted within 30 days",
        ["members.EvidenceViews"] = "None. Hold only IDs, and which administrator looked",
        ["members.Members"] = "All",
        ["members.OutgoingAlerts"] = "None. Delivered within a minute",
        ["members.Suspensions"] = "All, without the private note and who did it",
        ["members.Verifications"] = "All, without who decided",
        ["members.Vouches"] = "All, given and received",
        ["moderation.CaseEvents"] = "None. What the staff did",
        ["moderation.Cases"] = "Only what the member was told",
        ["moderation.ConversationAccesses"] = "None. Hold only IDs, and which moderator looked",
        ["moderation.OutgoingAlerts"] = "None. Delivered within a minute",
        ["moderation.Reports"] = "Those that the member sent, but not those about them",
        ["ordering.BuyerAccounts"] = "All that they set as a seller. As a buyer, unless the seller blocked them",
        ["ordering.CreditSettings"] = "All for the member's business",
        ["ordering.CartLines"] = "All products in the member's carts",
        ["ordering.Carts"] = "All",
        ["ordering.Orders"] = "All that they placed or received",
        ["ordering.OrderLines"] = "All of those orders",
        ["ordering.OrderSteps"] = "All of those orders",
        ["ordering.OrderVats"] = "All of those orders",
        ["ordering.Invoices"] = "All of those orders",
        ["ordering.Payments"] = "All of those orders. The seller's notes only for the seller",
        ["ordering.CreditNotes"] = "All of those orders",
        ["ordering.CreditNoteVats"] = "All of those orders",
        ["ordering.Disputes"] = "All of those orders",
        ["ordering.DisputeMessages"] = "All of those orders",
        ["ordering.Withdrawals"] = "All of those orders, with the products",
        ["ordering.DocumentEmails"] = "Left out. Holds only which document waits to be emailed",
        ["ordering.OutgoingAlerts"] = "Left out, because each is delivered within a minute",
        ["ordering.Ratings"] = "Given, with the order. Received, without the author and the order",
        ["ordering.SavedAddresses"] = "All",
        ["ordering.SellerLedgers"] = "Left out. It repeats the last numbers",
        ["security.RefusedRequests"] = "None. Security records",
        ["sharing.Interests"] = "All registered by the member",
        ["sharing.Listings"] = "All",
        ["sharing.OutgoingAlerts"] = "None. Delivered within a minute",
        ["sharing.Photos"] = "All",
        ["sharing.ProjectReviews"] = "All, by and about the member",
        ["sharing.Projects"] = "All organised by the member",
        ["sharing.VolunteerCommitments"] = "All made by the member"
    };

    [Fact]
    public async Task Should_HaveDecidedAboutEveryTable() =>
        Assert.Equal(
            Tables.Keys.Order(StringComparer.Ordinal),
            (await WithAsync<MembersDbContext, List<string>>(db => db.Database.SqlQuery<string>(
                $"""
                 SELECT s.name + '.' + t.name AS Value FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
                 WHERE t.name <> '__EFMigrationsHistory'
                 """).ToListAsync())).Order(StringComparer.Ordinal));

    [Fact]
    public async Task Should_HoldEverythingTheMemberCanSee_AndNothingElse()
    {
        HttpClient dan = await SignInAsync("dan", "Dan <script>alert(1)</script>");
        Guid alice = await MemberIdAsync(Alice), bob = await MemberIdAsync(Bob), carol = await MemberIdAsync(Carol), danId = await MemberIdAsync(dan);
        await ArrangeALoanWithAClaimAsync();
        await ArrangeWhatOthersDidAsync(alice, bob, carol, danId);
        using var draft = await Alice.PostAsJsonAsync(CatalogueTests.Path, CatalogueTests.Draft("EXPORT-01"));
        draft.EnsureSuccessStatusCode();
        using var settings = await Alice.PutAsJsonAsync("/api/v1/catalogue/me/delivery",
            new { version = Guid.Empty, collection = true, fees = new Dictionary<string, decimal> { ["Donegal"] = 5m } });
        settings.EnsureSuccessStatusCode();

        Dictionary<string, byte[]> files = await DownloadAsync("alice");

        string page = Encoding.UTF8.GetString(files[DataExporter.PageName]), json = Encoding.UTF8.GetString(files[DataExporter.JsonName]);
        JsonElement data = JsonDocument.Parse(json).RootElement;
        Assert.Equal(
            [
                "formatVersion", "exportedAt", "account", "profile", "verifications", "vouchesGiven", "vouchesReceived",
                "blockedMembers", "suspensions", "listings", "projects", "volunteerCommitments", "projectReviewsWritten",
                "projectReviewsReceived", "listingInterests", "requests", "reviewsWritten", "reviewsReceived", "payouts", "alerts",
                "emailPreferences", "reportsSent", "decisionsAboutYou", "marketplaceRoles", "businessProfile",
                "businessProfileChanges", "affiliations", "meetingRequests", "salespersonCalendar", "postMeetingLogs", "salesOpportunities", "productOutreach", "salesCoachingNotes", "salesTerritories", "salesTerritoryAssignments", "tradeLocations", "locationAssignments", "locationVisits", "products", "delivery", "groupRequests", "productChanges", "restockRequests", "categoryVisits", "buyingGroups", "dismissedGroupSuggestions", "carts",
                "savedAddresses", "ordersPlaced", "ordersReceived", "ratingsGiven", "ratingsReceived", "creditSettings",
                "sellerTerms"
            ],
            data.EnumerateObject().Select(section => section.Name));
        string words = WebUtility.HtmlDecode(page);
        foreach (string expected in new[]
                 {
                     "alice O'Néill", "alice@example.com", "2026-06-01", "Ally", "Cobh, Co. Cork", "Identity checked", "Ladder", "Six metres",
                     "Bobby", "Painting", "Saturday", "Eggs", "At the <b>gate</b>", "See you & your van", "I will bring it back",
                     "A rung broke", "It was cracked before", "Mend it", "When did it break?", "Bobby was kind", "Ally was patient",
                     "Dan <script>alert(1)</script>", "Suspended for a day", "Be polite", "Bob shouted at me",
                     "Ally Wholesale", "ally-trade@example.ie", "IE1234567T", "Wholesaler",
                     "Experienced in Munster retail", "EXPORT-01", "Donegal", "acct_alice"
                 })
        {
            Assert.Contains(expected, words);
            Assert.Contains(JsonSerializer.Serialize(expected, new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
            })[1..^1], json);
        }

        // What someone wrote never becomes part of the page.
        Assert.DoesNotContain("<script", page);
        Assert.DoesNotContain("<b>gate", page);
        foreach (string held in new[]
                 {
                     "Hidden remark", "Alice frightened me", "Between Carol and Dan", "Somebody else's drill", "Caz", "Only for the staff",
                     "the-admin", "the-moderator", "Dan Secret Shop", "Secret Dan Carol deal", "acct_dan"
                 })
            Assert.All(files.Values, file => Assert.DoesNotContain(held, Encoding.UTF8.GetString(file)));
        Assert.Contains("Who reported you", page);
        Assert.Contains("Whether another member or a seller blocked you", page);

        // One photo of the listing, and one from each side of the claim.
        string[] photos = [.. files.Keys.Where(name => name.StartsWith("photos/"))];
        Assert.Equal(3, photos.Length);
        Assert.Equal(5, files.Count);
        Assert.All(photos, name =>
        {
            Assert.Contains($"<img src=\"{name}\"", page);
            Assert.Contains($"\"{name}\"", json);
            using SKBitmap? photo = SKBitmap.Decode(files[name]);
            Assert.Equal((20, 10), (photo?.Width, photo?.Height));
        });

        JsonElement request = Assert.Single(data.GetProperty("requests").EnumerateArray());
        Assert.Equal(("You", "Bobby"), (request.GetProperty("offeredBy").GetString(), request.GetProperty("askedBy").GetString()));
        Assert.Equal("Completed", request.GetProperty("exchange").GetProperty("status").GetString());
        JsonElement payment = request.GetProperty("exchange").GetProperty("payment");
        Assert.Equal((37, 713), (payment.GetProperty("platformShareCents").GetInt32(), payment.GetProperty("netCents").GetInt32()));
        Assert.Equal(500, Assert.Single(payment.GetProperty("refunds").EnumerateArray()).GetProperty("cents").GetInt32());
        Assert.Equal(
            [("You", "See you & your van"), ("Bobby", "I will bring it back")],
            request.GetProperty("messages").EnumerateArray().Where(message => message.GetProperty("text").GetString() != "")
                .Select(message => (message.GetProperty("from").GetString(), message.GetProperty("text").GetString())));
        Assert.Equal("Upheld", Assert.Single(data.GetProperty("reportsSent").EnumerateArray()).GetProperty("result").GetString());
        Assert.Equal("Warned", Assert.Single(data.GetProperty("decisionsAboutYou").EnumerateArray()).GetProperty("result").GetString());
    }

    [Fact]
    public async Task Should_NotSayWhatAMemberWhoLeftWrote()
    {
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Bob, "Between us"));
        await CloseAsync(Alice, reason: null);
        await WithAsync<ExchangesDbContext, int>(db => db.Messages.ExecuteUpdateAsync(update => update
            .SetProperty(message => message.IsDeleted, true).SetProperty(message => message.MustErase, true)));

        Dictionary<string, byte[]> files = await DownloadAsync("alice");

        Assert.All(files.Values, file => Assert.DoesNotContain("Between us", Encoding.UTF8.GetString(file)));
        Assert.Contains("Deleted, because its author left", Encoding.UTF8.GetString(files[DataExporter.PageName]));
    }

    [Fact]
    public async Task Should_TellTheMember_EachTimeACopyIsMade()
    {
        Dictionary<string, byte[]> first = await DownloadAsync("alice");
        Guid alice = await MemberIdAsync(Alice);
        Assert.Equal(("DataDownloaded", alice, "", null), Read((await AlertsAsync(Alice))[0]));
        Assert.DoesNotContain("DataDownloaded", Encoding.UTF8.GetString(first[DataExporter.JsonName]));

        Assert.Contains("DataDownloaded", Encoding.UTF8.GetString((await DownloadAsync("alice"))[DataExporter.JsonName]));
        Assert.Equal(2, (await AlertsAsync(Alice)).Count(alert => Read(alert).Item1 == "DataDownloaded"));
        Assert.DoesNotContain(await AlertsAsync(Bob), alert => Read(alert).Item1 == "DataDownloaded");
    }

    [Theory]
    [InlineData("alice", 4, HttpStatusCode.OK)]
    [InlineData("alice", 6, HttpStatusCode.Unauthorized)]
    [InlineData("alice", null, HttpStatusCode.Unauthorized)]
    [InlineData("", 1, HttpStatusCode.Forbidden)] // an application, which has no account
    [InlineData("someone-new", 1, HttpStatusCode.NotFound)]
    public async Task Should_WantAFreshSignInByAMember(string account, int? minutes, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await ExportAsync(account, minutes);

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
        {
            Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("coop-market-data-2026-07-01.zip", response.Content.Headers.ContentDisposition?.FileName);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
        else
        {
            Assert.DoesNotContain(await AlertsAsync(Alice), alert => Read(alert).Item1 == "DataDownloaded");
        }
    }

    [Fact]
    public async Task Should_RefuseAVisitor()
    {
        using HttpClient visitor = OpenVisitor();
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(visitor.PostAsync("/api/v1/members/me/export", null)));
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK)] // suspended
    [InlineData(false, HttpStatusCode.Forbidden)] // leaving
    public async Task Should_LetASuspendedMemberHaveACopy_ButNotOneWhoIsLeaving(bool isSuspended, HttpStatusCode expected)
    {
        Guid alice = await MemberIdAsync(Alice);
        await WithAsync<MembersDbContext, int>(db =>
        {
            if (isSuspended)
                db.Suspensions.Add(NewSuspension(alice));
            else
                db.Departures.Add(new Departure { AccountId = "alice", MemberId = alice, StartedAtUtc = Clock.GetUtcNow() });
            return db.SaveChangesAsync();
        });

        using HttpResponseMessage response = await ExportAsync("alice");

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("alerts.Alerts")]
    [InlineData("commerce.Businesses")]
    [InlineData("exchanges.Claims")]
    [InlineData("moderation.Reports")]
    [InlineData("sharing.Photos")]
    [InlineData(null)] // the sign-in server
    public async Task Should_SendNothing_When_APartIsMissing(string? table)
    {
        SignInServer.IsUnreachable = table is null;
        if (table is not null)
            await RenameAsync(table, "Broken");

        using HttpResponseMessage response = await ExportAsync("alice");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.NotEqual("application/zip", response.Content.Headers.ContentType?.MediaType);
        SignInServer.IsUnreachable = false;
        if (table is not null)
            await RenameAsync(table.Split('.')[0] + ".Broken", table.Split('.')[1]);
        Assert.DoesNotContain(await AlertsAsync(Alice), alert => Read(alert).Item1 == "DataDownloaded");
        Assert.NotEmpty(await DownloadAsync("alice"));
    }

    [Fact]
    public async Task Should_MakeOneCopyAtATimeForEachMember()
    {
        var reading = new TaskCompletionSource();
        SignInServer.Delay = reading.Task;
        Task<HttpResponseMessage> first = ExportAsync("alice"), second = ExportAsync("alice"), other = ExportAsync("bob");

        using HttpResponseMessage refused = await await Task.WhenAny(first, second);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        reading.SetResult();
        HttpResponseMessage[] answers = await Task.WhenAll(first, second, other);

        Assert.Equal(2, answers.Count(answer => answer.StatusCode == HttpStatusCode.OK));
        Assert.NotEmpty(await DownloadAsync("alice"));
    }

    [Fact]
    public async Task Should_SayWhichPhotosAreMissing_AndBreakOff_When_OneCantBeRead()
    {
        var gone = new ExportPhoto(Guid.NewGuid(), _ => Task.FromResult<byte[]?>(null));
        using var output = new MemoryStream();
        await new PreparedExport(Clock.GetUtcNow(), "", [], [gone]).WriteAsync(output, CancellationToken.None);
        using (var zip = new ZipArchive(output))
        using (var reader = new StreamReader(zip.GetEntry(DataExporter.MissingName)!.Open()))
            Assert.Contains(gone.Path, await reader.ReadToEndAsync());

        var broken = new ExportPhoto(Guid.NewGuid(), _ => throw new IOException("The database is gone."));
        await Assert.ThrowsAsync<IOException>(() =>
            new PreparedExport(Clock.GetUtcNow(), "", [], [broken]).WriteAsync(new MemoryStream(), CancellationToken.None));
    }

    /// <summary>Alice lends Bob the ladder. It comes back damaged, they settle that, and then review each other.</summary>
    private async Task ArrangeALoanWithAClaimAsync()
    {
        await SetAreaAsync(Alice, "Cobh, Co. Cork");
        await WriteAsync(Alice, "See you & your van");
        await WriteAsync(Bob, "I will bring it back");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync(
            $"/api/v1/exchanges/{RequestId}/handover-plans/{Guid.NewGuid()}",
            new { method = "Meet", day = "2026-07-02", time = "18:30", place = "At the <b>gate</b>" })));
        await HandOverAsync();
        await ReturnAsync(Alice);
        Assert.Equal(HttpStatusCode.NoContent, await RaiseAsync(photos: [Photo()]));
        Assert.Equal(HttpStatusCode.NoContent, await DisputeAsync(Bob, [Photo()]));
        Guid bob = await MemberIdAsync(Bob);
        await WithAsync<ExchangesDbContext, int>(db =>
        {
            db.ClaimQuestions.Add(new ClaimQuestion
            {
                Id = Guid.NewGuid(), ClaimId = ClaimId, MemberId = bob, Text = "When did it break?", AskedBy = "the-moderator",
                AskedAtUtc = Clock.GetUtcNow()
            });
            return db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.NoContent, await AcceptAsync(Bob, await WantedIdAsync()));
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Alice, "Bobby was kind"));
        Assert.Equal(HttpStatusCode.NoContent, await ReviewAsync(Bob, "Ally was patient"));
    }

    private async Task ArrangeWhatOthersDidAsync(Guid alice, Guid bob, Guid carol, Guid dan)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        await WithAsync<ExchangesDbContext, int>(async db =>
        {
            Exchange exchange = await db.Exchanges.SingleAsync(loan => loan.Id == RequestId);
            exchange.Payment = new SharingPayment { GrossCents = 1250, PlatformShareCents = 62 };
            exchange.Payment.Complete(now);
            exchange.Refund(ClaimId, 500, now);
            db.PayoutAccounts.AddRange(
                new PayoutAccount { MemberId = alice, AccountId = "acct_alice", CreatedAtUtc = now },
                new PayoutAccount { MemberId = dan, AccountId = "acct_dan", CreatedAtUtc = now });
            return await db.SaveChangesAsync();
        });
        await WithAsync<CommerceDbContext, int>(db =>
        {
            var aliceBusiness = new Business
            {
                Id = Guid.NewGuid(), OwnerMemberId = alice, Name = "Ally Wholesale",
                ContactEmail = "ally-trade@example.ie", VatNumber = "IE1234567T",
                AddressLine1 = "1 Quay Road", Place = "Cobh, Co. Cork", IsComplete = true,
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            var danBusiness = new Business
            {
                Id = Guid.NewGuid(), OwnerMemberId = dan, Name = "Dan Secret Shop",
                ContactEmail = "dan-secret@example.ie", IsNotVatRegistered = true,
                AddressLine1 = "9 Private Street", Place = "Cork", IsComplete = true,
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            db.MemberRoles.AddRange(
                new MemberRole { MemberId = alice, Role = CommerceRole.Wholesaler, IsDefault = true, AddedAtUtc = now },
                new MemberRole { MemberId = dan, Role = CommerceRole.Retailer, IsDefault = true, AddedAtUtc = now });
            db.Businesses.AddRange(aliceBusiness, danBusiness);
            db.BusinessChanges.Add(new BusinessChange
            {
                Id = Guid.NewGuid(), BusinessId = aliceBusiness.Id, ChangedByMemberId = alice,
                ChangedAtUtc = now, ChangedFields = "Created", Name = aliceBusiness.Name,
                ContactEmail = aliceBusiness.ContactEmail, VatNumber = aliceBusiness.VatNumber,
                AddressLine1 = aliceBusiness.AddressLine1, Place = aliceBusiness.Place, IsComplete = true
            });
            db.Affiliations.AddRange(
                new Affiliation
                {
                    Id = Guid.NewGuid(), BusinessId = aliceBusiness.Id,
                    WholesalerMemberId = alice, SalespersonMemberId = bob,
                    Status = AffiliationStatus.Accepted, Note = "Experienced in Munster retail",
                    RequestedAtUtc = now, DecidedAtUtc = now
                },
                new Affiliation
                {
                    Id = Guid.NewGuid(), BusinessId = danBusiness.Id,
                    WholesalerMemberId = dan, SalespersonMemberId = carol,
                    Status = AffiliationStatus.Pending, Note = "Secret Dan Carol deal",
                    RequestedAtUtc = now
                });
            return db.SaveChangesAsync();
        });
        await WithAsync<MembersDbContext, int>(db =>
        {
            var check = new Verification { Id = Guid.NewGuid(), MemberId = alice, Kind = VerificationKind.Identity, SentAtUtc = now };
            check.Close(VerificationStatus.Rejected, now, "the-admin", "Identity checked");
            Suspension suspension = NewSuspension(alice);
            suspension.End("the-admin", now);
            db.AddRange(
                check, suspension,
                new Vouch { AuthorId = alice, SubjectId = bob, CreatedAtUtc = now },
                new Vouch { AuthorId = bob, SubjectId = alice, CreatedAtUtc = now },
                new Block { BlockerId = alice, BlockedId = dan, CreatedAtUtc = now },
                new Block { BlockerId = carol, BlockedId = alice, CreatedAtUtc = now });
            return db.SaveChangesAsync();
        });
        await WithAsync<ModerationDbContext, int>(db =>
        {
            ModerationCase waiting = NewCase(alice, carol, "Alice frightened me", now), dismissed = NewCase(alice, carol, "Alice frightened me", now),
                warned = NewCase(alice, carol, "Alice frightened me", now), sent = NewCase(bob, alice, "Bob shouted at me", now);
            dismissed.Close(CaseOutcome.Dismissed, "Only for the staff", "the-moderator", now);
            warned.Close(CaseOutcome.Warned, "Be polite", "the-moderator", now);
            sent.Close(CaseOutcome.Warned, "Only for the staff", "the-moderator", now);
            db.AddRange(waiting, dismissed, warned, sent);
            return db.SaveChangesAsync();
        });
        await WithAsync<ExchangesDbContext, int>(db =>
        {
            var request = new ListingRequest
            {
                Id = Guid.NewGuid(), ListingId = Guid.NewGuid(), ListingKind = ListingKind.Item, ListingTitle = "Somebody else's drill",
                SharerId = dan, SeekerId = carol, Purpose = "Between Carol and Dan", Timing = "", CreatedAtUtc = now, ExpiresAtUtc = now,
                Status = RequestStatus.Accepted
            };
            request.Exchange = new Exchange { Id = request.Id };
            db.Add(request);
            db.Add(new ExchangeMessage
            {
                Id = Guid.NewGuid(), ExchangeId = request.Id, AuthorId = dan, SentAtUtc = now, Text = "Between Carol and Dan"
            });
            db.Add(new Review
            {
                ExchangeId = request.Id, AuthorId = dan, SubjectId = carol, Rating = 5, Comment = "Between Carol and Dan", CreatedAtUtc = now
            });
            return db.SaveChangesAsync();
        });
    }

    private static ModerationCase NewCase(Guid about, Guid reporter, string details, DateTimeOffset now)
    {
        var moderated = new ModerationCase
        {
            SubjectType = ReportSubject.Member, SubjectId = about, MemberId = about, Title = "", OpenedAtUtc = now
        };
        moderated.Add(new Report
        {
            Id = Guid.NewGuid(), ReporterId = reporter, Reason = ReportReason.Other, Details = details, ReportedAtUtc = now
        });
        return moderated;
    }

    private Suspension NewSuspension(Guid memberId) => new()
    {
        Id = Guid.NewGuid(), MemberId = memberId, Reason = "Suspended for a day", PrivateNote = "Hidden remark", StartedBy = "the-admin",
        StartedAtUtc = Clock.GetUtcNow()
    };

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Unused" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<int> RenameAsync(string table, string name) => WithAsync<MembersDbContext, int>(
        db => db.Database.ExecuteSqlAsync($"EXEC sp_rename {table}, {name}"));

    private async Task<HttpResponseMessage> ExportAsync(string account, int? minutes = 1)
    {
        string signedInAt = minutes is { } ago ? $"||{Clock.GetUtcNow().AddMinutes(-ago).ToUnixTimeSeconds()}" : "";
        using HttpClient client = SignInAs(account, signedInAt);
        return await client.PostAsync("/api/v1/members/me/export", null);
    }

    private async Task<Dictionary<string, byte[]>> DownloadAsync(string account)
    {
        using HttpResponseMessage response = await ExportAsync(account);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        var files = new Dictionary<string, byte[]>();
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using var content = new MemoryStream();
            await using Stream stream = await entry.OpenAsync();
            await stream.CopyToAsync(content);
            files.Add(entry.FullName, content.ToArray());
        }

        return files;
    }
}
