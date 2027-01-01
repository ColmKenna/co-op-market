using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers Salesperson-to-Retailer meeting requests and Retailer responses against SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MeetingTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string MeetingsPath = "/api/v1/meetings";
    private Guid _wholesalerId;
    private Guid _otherWholesalerId;
    private Guid _retailerId;
    private Guid _productId;
    private Guid _otherProductId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        // Alice = Wholesaler, Bob = Retailer, Carol = Salesperson
        await GrantRoleAsync(Alice, "Wholesaler");
        await GrantRoleAsync(Bob, "Retailer");
        await GrantRoleAsync(Carol, "Salesperson");

        _wholesalerId = await SaveCompleteBusinessAsync(Alice, "Emerald Growers", "Cobh, Co. Cork", "IE1234567T");
        _retailerId = await SaveCompleteBusinessAsync(Bob, "Cobh Corner Shop", "Cobh, Co. Cork", "IE1234567WA");
        await GrantRoleAsync(Bob, "Wholesaler");
        _otherWholesalerId = _retailerId;

        _productId = await SeedActiveProductAsync(Alice, _wholesalerId, "Organic Apples", "APP-1", 10m);
        _otherProductId = await SeedActiveProductAsync(Bob, _otherWholesalerId, "Other Beans", "OTH-1", 8m);
    }

    [Fact]
    public async Task Should_BlockUnaffiliatedSalesperson_AndAllowValidRequestWithConflictCheckAndCancel()
    {
        SwitchTo(Carol, "Salesperson");
        DateTimeOffset future = Clock.GetUtcNow().AddDays(3);

        // Unaffiliated salesperson is blocked (403 Forbidden).
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = future,
            durationMinutes = 30,
            locationType = "InPerson",
            agenda = "Intro meeting"
        })));

        // Establish active affiliation between Carol (Salesperson) and Alice (Wholesaler).
        await AffiliateAsync(Carol, Alice, _wholesalerId);

        // Past date rejected (400).
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = Clock.GetUtcNow().AddHours(-2),
            durationMinutes = 30,
            locationType = "InPerson",
            agenda = "Past meeting"
        })));

        // Product from a different wholesaler rejected (400).
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = future,
            durationMinutes = 30,
            locationType = "InPerson",
            agenda = "Wrong product",
            productIds = new[] { _otherProductId }
        })));

        // Valid meeting request with 1 product reference succeeds (201).
        using HttpResponseMessage sent = await Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = future,
            durationMinutes = 45,
            locationType = "InPerson",
            agenda = "Discuss seasonal apple supply",
            productIds = new[] { _productId }
        });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Guid meetingId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Retailer receives MeetingRequested alert with represented wholesaler name.
        Assert.Contains(await AlertsAsync(Bob), a => Read(a).Item1 == "MeetingRequested" && Read(a).Item3?.Contains("Emerald Growers") == true);

        // Seed a confirmed meeting overlapping future+15m to verify schedule conflict warning.
        Guid existingId = Guid.NewGuid();
        Guid carolMemberId = await MemberIdAsync(Carol);
        Guid bobMemberId = await MemberIdAsync(Bob);
        await WithAsync<CommerceDbContext, int>(db =>
        {
            db.MeetingRequests.Add(new MeetingRequest
            {
                Id = existingId,
                SalespersonMemberId = carolMemberId,
                WholesalerBusinessId = _wholesalerId,
                RetailerBusinessId = _retailerId,
                RetailerMemberId = bobMemberId,
                ProposedStartUtc = future.AddMinutes(15),
                DurationMinutes = 30,
                LocationType = MeetingLocationType.Virtual,
                Agenda = "Existing confirmed call",
                Status = MeetingStatus.Confirmed,
                ProposedByMemberId = carolMemberId,
                CreatedAtUtc = Clock.GetUtcNow(),
                UpdatedAtUtc = Clock.GetUtcNow(),
                ConfirmedAtUtc = Clock.GetUtcNow()
            });
            return db.SaveChangesAsync();
        });

        // Overlapping request without confirmConflict returns 409 Conflict with conflict payload.
        using HttpResponseMessage conflictResp = await Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = future,
            durationMinutes = 45,
            locationType = "Virtual",
            agenda = "Overlapping pitch"
        });
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        JsonElement conflictJson = await conflictResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(conflictJson.GetProperty("conflict").GetBoolean());

        // Resubmitting with confirmConflict: true succeeds.
        using HttpResponseMessage forced = await Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = future,
            durationMinutes = 45,
            locationType = "Virtual",
            agenda = "Overlapping pitch",
            confirmConflict = true
        });
        Assert.Equal(HttpStatusCode.Created, forced.StatusCode);

        // Salesperson cancels original pending request with reason -> Retailer alerted & status Cancelled.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.PostAsJsonAsync($"{MeetingsPath}/{meetingId}/cancel", new
        {
            reason = "Scheduling change"
        })));
        Assert.Contains(await AlertsAsync(Bob), a => Read(a).Item1 == "MeetingCancelled");

        SwitchTo(Bob, "Retailer");
        JsonElement retailerView = await Bob.GetFromJsonAsync<JsonElement>(MeetingsPath);
        Assert.Contains(
            retailerView.GetProperty("items").EnumerateArray(),
            m => m.GetProperty("id").GetGuid() == meetingId && m.GetProperty("status").GetString() == "Cancelled");
    }

    [Fact]
    public async Task Should_AcceptDeclineRescheduleThreeRounds_AndAutoExpireAfter7Days()
    {
        await AffiliateAsync(Carol, Alice, _wholesalerId);
        DateTimeOffset start = Clock.GetUtcNow().AddDays(5);

        // 1. Accept flow
        Guid acceptId = await SendMeetingAsync(start, "Initial pitch", [_productId]);
        SwitchTo(Bob, "Retailer");
        JsonElement pendingList = await Bob.GetFromJsonAsync<JsonElement>(MeetingsPath);
        JsonElement item = pendingList.GetProperty("items").EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == acceptId);
        Assert.Equal("Emerald Growers", item.GetProperty("wholesalerName").GetString());
        Assert.Single(item.GetProperty("productReferences").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{MeetingsPath}/{acceptId}/accept", new { })));
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "MeetingAccepted");

        // 2. Decline with reason
        Guid declineId = await SendMeetingAsync(start.AddDays(1), "Second pitch", []);
        SwitchTo(Bob, "Retailer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{MeetingsPath}/{declineId}/decline", new
        {
            reason = "Already stocked"
        })));
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "MeetingDeclined" && Read(a).Item3?.Contains("Already stocked") == true);

        // 3. Reschedule through 3 rounds; 4th attempt auto-expires notifying BOTH parties
        Guid rescheduleId = await SendMeetingAsync(start.AddDays(2), "Reschedule test", []);
        for (int round = 1; round <= 3; round++)
        {
            bool retailerTurn = round % 2 == 1;
            SwitchTo(retailerTurn ? Bob : Carol, retailerTurn ? "Retailer" : "Salesperson");
            using HttpResponseMessage r = await (retailerTurn ? Bob : Carol).PostAsJsonAsync($"{MeetingsPath}/{rescheduleId}/reschedule", new
            {
                proposedStartUtc = start.AddDays(2 + round),
                durationMinutes = 30
            });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            JsonElement body = await r.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Rescheduling", body.GetProperty("status").GetString());
            Assert.Equal(round, body.GetProperty("rescheduleRoundCount").GetInt32());
        }
        // 4th attempt (Carol's turn) -> Expired!
        SwitchTo(Carol, "Salesperson");
        using HttpResponseMessage expiredRound = await Carol.PostAsJsonAsync($"{MeetingsPath}/{rescheduleId}/reschedule", new
        {
            proposedStartUtc = start.AddDays(10),
            durationMinutes = 30
        });
        Assert.Equal(HttpStatusCode.OK, expiredRound.StatusCode);
        Assert.Equal("Expired", (await expiredRound.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Contains(await AlertsAsync(Bob), a => Read(a).Item1 == "MeetingExpired");
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "MeetingExpired");

        // 4. Unanswered 7-day auto-expiry
        Guid staleId = await SendMeetingAsync(start.AddDays(20), "No response meeting", []);
        Clock.Advance(TimeSpan.FromDays(8));
        await WithAsync<CoopMarket.Api.Modules.Commerce.Meetings, int>(async service =>
        {
            await service.ExpirePendingAsync(CancellationToken.None);
            return 0;
        });
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<CommerceDbContext>, int>(async alerts =>
        {
            await alerts.DeliverAsync(CancellationToken.None);
            return 0;
        });
        SwitchTo(Bob, "Retailer");
        JsonElement afterExpiry = await Bob.GetFromJsonAsync<JsonElement>(MeetingsPath);
        Assert.Contains(
            afterExpiry.GetProperty("items").EnumerateArray(),
            m => m.GetProperty("id").GetGuid() == staleId && m.GetProperty("status").GetString() == "Expired");
        Assert.True((await AlertsAsync(Bob)).Count(a => Read(a).Item1 == "MeetingExpired") >= 2);
        Assert.True((await AlertsAsync(Carol)).Count(a => Read(a).Item1 == "MeetingExpired") >= 2);
    }

    [Fact]
    public async Task Should_ConsolidateSalespersonCalendar_FlagTerritoryGroups_FilterByRegion_AndManageBlockedTime()
    {
        await AffiliateAsync(Carol, Alice, _wholesalerId);

        // Seed a 2nd retailer in Cork and a 3rd retailer in Dublin, and a 2nd wholesaler for Carol.
        Guid corkRetailer2 = Guid.NewGuid();
        Guid corkRetailer2Owner = Guid.NewGuid();
        Guid dublinRetailer = Guid.NewGuid();
        Guid dublinRetailerOwner = Guid.NewGuid();
        Guid carolMemberId = await MemberIdAsync(Carol);
        Guid wholesaler2 = Guid.NewGuid();
        Guid wholesaler2Owner = Guid.NewGuid();
        DateTimeOffset now = Clock.GetUtcNow();
        await WithAsync<CommerceDbContext, int>(db =>
        {
            db.Businesses.AddRange(
                new Business
                {
                    Id = corkRetailer2, OwnerMemberId = corkRetailer2Owner, Name = "Bantry Grocer",
                    ContactEmail = "bantry@example.ie", IsNotVatRegistered = true, AddressLine1 = "1 Quay",
                    Place = "Bantry, Co. Cork", Phone = "027 555 0100", IsComplete = true, CreatedAtUtc = now, UpdatedAtUtc = now
                },
                new Business
                {
                    Id = dublinRetailer, OwnerMemberId = dublinRetailerOwner, Name = "Liffey Mart",
                    ContactEmail = "liffey@example.ie", IsNotVatRegistered = true, AddressLine1 = "10 Eden Quay",
                    Place = "Dublin, Co. Dublin", Phone = "01 555 0100", IsComplete = true, CreatedAtUtc = now, UpdatedAtUtc = now
                },
                new Business
                {
                    Id = wholesaler2, OwnerMemberId = wholesaler2Owner, Name = "Atlantic Foods",
                    ContactEmail = "atlantic@example.ie", IsNotVatRegistered = true, AddressLine1 = "5 Pier",
                    Place = "Galway, Co. Galway", Phone = "091 555 0100", IsComplete = true, CreatedAtUtc = now, UpdatedAtUtc = now
                });
            db.Affiliations.Add(new Affiliation
            {
                Id = Guid.NewGuid(), BusinessId = wholesaler2, WholesalerMemberId = wholesaler2Owner,
                SalespersonMemberId = carolMemberId, Status = AffiliationStatus.Accepted,
                RequestedAtUtc = now, DecidedAtUtc = now
            });
            DateTimeOffset monday = now.AddDays(7);
            int toMonday = ((int)monday.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            DateTimeOffset weekStart = monday.AddDays(-toMonday).Date.AddHours(10);
            Guid bobMemberId = db.Businesses.Where(b => b.Id == _retailerId).Select(b => b.OwnerMemberId).Single();

            db.MeetingRequests.AddRange(
                new MeetingRequest
                {
                    Id = Guid.NewGuid(), SalespersonMemberId = carolMemberId, WholesalerBusinessId = _wholesalerId,
                    RetailerBusinessId = _retailerId, RetailerMemberId = bobMemberId,
                    ProposedStartUtc = weekStart, DurationMinutes = 60, LocationType = MeetingLocationType.InPerson,
                    Agenda = "Cork 1", Status = MeetingStatus.Confirmed, ProposedByMemberId = carolMemberId,
                    CreatedAtUtc = now, UpdatedAtUtc = now, ConfirmedAtUtc = now
                },
                new MeetingRequest
                {
                    Id = Guid.NewGuid(), SalespersonMemberId = carolMemberId, WholesalerBusinessId = wholesaler2,
                    RetailerBusinessId = corkRetailer2, RetailerMemberId = corkRetailer2Owner,
                    ProposedStartUtc = weekStart.AddDays(1), DurationMinutes = 45, LocationType = MeetingLocationType.InPerson,
                    Agenda = "Cork 2", Status = MeetingStatus.Confirmed, ProposedByMemberId = carolMemberId,
                    CreatedAtUtc = now, UpdatedAtUtc = now, ConfirmedAtUtc = now
                },
                new MeetingRequest
                {
                    Id = Guid.NewGuid(), SalespersonMemberId = carolMemberId, WholesalerBusinessId = wholesaler2,
                    RetailerBusinessId = dublinRetailer, RetailerMemberId = dublinRetailerOwner,
                    ProposedStartUtc = weekStart.AddDays(2), DurationMinutes = 30, LocationType = MeetingLocationType.Virtual,
                    Agenda = "Dublin 1", Status = MeetingStatus.Confirmed, ProposedByMemberId = carolMemberId,
                    CreatedAtUtc = now, UpdatedAtUtc = now, ConfirmedAtUtc = now
                });
            return db.SaveChangesAsync();
        });

        DateTimeOffset targetDay = now.AddDays(7);
        int delta = ((int)targetDay.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        string weekDate = DateOnly.FromDateTime(targetDay.AddDays(-delta).Date).ToString("yyyy-MM-dd");

        SwitchTo(Carol, "Salesperson");
        // Blocked time create -> appears in calendar -> delete.
        using HttpResponseMessage createdBlock = await Carol.PostAsJsonAsync($"{MeetingsPath}/blocked-time", new
        {
            title = "Admin focus",
            startUtc = targetDay.AddDays(-delta).Date.AddHours(14),
            durationMinutes = 60,
            notes = "Monthly report"
        });
        Assert.Equal(HttpStatusCode.Created, createdBlock.StatusCode);
        Guid blockId = (await createdBlock.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        JsonElement weekCal = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/calendar?view=week&date={weekDate}");
        Assert.Equal(3, weekCal.GetProperty("meetings").GetArrayLength());
        Assert.Single(weekCal.GetProperty("entries").EnumerateArray(), e => e.GetProperty("id").GetGuid() == blockId);
        var corkGroup = Assert.Single(weekCal.GetProperty("territoryGroups").EnumerateArray());
        Assert.Equal("Cork", corkGroup.GetProperty("region").GetString());
        Assert.Equal(2, corkGroup.GetProperty("meetingCount").GetInt32());

        // Region filter returns only Dublin meeting.
        JsonElement dublinCal = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/calendar?view=week&date={weekDate}&region=Dublin");
        var onlyDublin = Assert.Single(dublinCal.GetProperty("meetings").EnumerateArray());
        Assert.Equal("Liffey Mart", onlyDublin.GetProperty("retailerName").GetString());

        // Reschedule conflict detection: Retailer proposes time overlapping Cork 1 -> hasScheduleConflict & accept 409 without confirmConflict.
        Guid rescheduleId = await SendMeetingAsync(targetDay.AddDays(15), "Conflict check", []);
        SwitchTo(Bob, "Retailer");
        using HttpResponseMessage rs = await Bob.PostAsJsonAsync($"{MeetingsPath}/{rescheduleId}/reschedule", new
        {
            proposedStartUtc = targetDay.AddDays(-delta).Date.AddHours(10).AddMinutes(15),
            durationMinutes = 30
        });
        Assert.Equal(HttpStatusCode.OK, rs.StatusCode);
        SwitchTo(Carol, "Salesperson");
        JsonElement list = await Carol.GetFromJsonAsync<JsonElement>(MeetingsPath);
        JsonElement flagged = list.GetProperty("items").EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == rescheduleId);
        Assert.True(flagged.GetProperty("hasScheduleConflict").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Carol.PostAsJsonAsync($"{MeetingsPath}/{rescheduleId}/accept", new { })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.PostAsJsonAsync($"{MeetingsPath}/{rescheduleId}/accept", new { confirmConflict = true })));

        // Delete blocked time.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.DeleteAsync($"{MeetingsPath}/blocked-time/{blockId}")));
    }

    [Fact]
    public async Task Should_TransitionToAwaitingLog_RemindAt48Hours_SaveLogUpdateOpportunityCreateTasks_AndLockAfter7Days()
    {
        await AffiliateAsync(Carol, Alice, _wholesalerId);
        DateTimeOffset start = Clock.GetUtcNow().AddHours(2);
        Guid meetingId = await SendMeetingAsync(start, "Outcome tracking pitch", [_productId]);
        SwitchTo(Bob, "Retailer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{MeetingsPath}/{meetingId}/accept", new { })));

        // Advance past meeting end -> AwaitingLog.
        Clock.Advance(TimeSpan.FromHours(4));
        await WithAsync<CoopMarket.Api.Modules.Commerce.Meetings, int>(async m =>
        {
            await m.CheckElapsedMeetingsAsync(CancellationToken.None);
            return 0;
        });
        SwitchTo(Carol, "Salesperson");
        JsonElement logView = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/{meetingId}/log");
        Assert.Equal("AwaitingLog", logView.GetProperty("status").GetString());

        // Advance 49h more -> 48h reminder alert sent.
        Clock.Advance(TimeSpan.FromHours(49));
        await WithAsync<CoopMarket.Api.Modules.Commerce.Meetings, int>(async m =>
        {
            await m.CheckElapsedMeetingsAsync(CancellationToken.None);
            return 0;
        });
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<CommerceDbContext>, int>(async a =>
        {
            await a.DeliverAsync(CancellationToken.None);
            return 0;
        });
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "MeetingLogReminder");

        // Save initial log as NoShow with follow-up task -> promptReschedule = true.
        DateTimeOffset followUpDue = Clock.GetUtcNow().AddDays(3);
        using HttpResponseMessage saved = await Carol.PutAsJsonAsync($"{MeetingsPath}/{meetingId}/log", new
        {
            attendanceOutcome = "NoShow",
            overallResult = "Neutral",
            notes = "Store manager was unavailable",
            orderPlaced = false,
            followUpTasks = new[] { new { title = "Call Cobh store manager", dueAtUtc = followUpDue, durationMinutes = 30 } }
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        JsonElement savedJson = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(savedJson.GetProperty("promptReschedule").GetBoolean());
        Assert.Equal(1, savedJson.GetProperty("followUpTasksCreated").GetInt32());

        // Verify follow-up task is in calendar.
        string calDate = DateOnly.FromDateTime(followUpDue.UtcDateTime).ToString("yyyy-MM-dd");
        JsonElement cal = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/calendar?view=week&date={calDate}");
        Assert.Contains(cal.GetProperty("entries").EnumerateArray(), e => e.GetProperty("title").GetString() == "Call Cobh store manager");

        // Edit within 7 days -> creates audit trail entry & advances opportunity to OrderPlaced.
        using HttpResponseMessage edited = await Carol.PutAsJsonAsync($"{MeetingsPath}/{meetingId}/log", new
        {
            attendanceOutcome = "Completed",
            overallResult = "Positive",
            notes = "Spoke later same day, placed order",
            orderPlaced = true
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        JsonElement editedJson = await edited.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("OrderPlaced", editedJson.GetProperty("opportunityStage").GetString());
        Assert.Equal(1, editedJson.GetProperty("editCount").GetInt32());

        // Advance past 7 days -> permanently read-only (409 Conflict).
        Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Carol.PutAsJsonAsync($"{MeetingsPath}/{meetingId}/log", new
        {
            attendanceOutcome = "Completed",
            overallResult = "Negative",
            notes = "Too late to edit"
        })));
        JsonElement afterLock = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/{meetingId}/log");
        Assert.False(afterLock.GetProperty("canEdit").GetBoolean());
        Assert.Single(afterLock.GetProperty("log").GetProperty("edits").EnumerateArray());
    }

    [Fact]
    public async Task Should_ShowWholesalerScopedBriefing_NewProspectIndicator_ColleagueFirstNameOnly_AndPrivateNotesIsolation()
    {
        await AffiliateAsync(Carol, Alice, _wholesalerId);
        DateTimeOffset start = Clock.GetUtcNow().AddDays(3);
        Guid meetingId = await SendMeetingAsync(start, "Briefing check", [_productId]);
        SwitchTo(Bob, "Retailer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{MeetingsPath}/{meetingId}/accept", new { })));

        // Zero orders and zero team logs -> New prospect indicator is true.
        SwitchTo(Carol, "Salesperson");
        JsonElement initialBriefing = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/{meetingId}/briefing");
        Assert.True(initialBriefing.GetProperty("isNewProspect").GetBoolean());
        Assert.Empty(initialBriefing.GetProperty("purchaseHistory").EnumerateArray());
        Assert.Empty(initialBriefing.GetProperty("teamLogs").EnumerateArray());

        // Carol saves private prep notes (> 1000 chars rejected, <= 1000 succeeds).
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(
            Carol.PutAsJsonAsync($"{MeetingsPath}/{meetingId}/private-notes", new { notes = new string('x', 1001) })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Carol.PutAsJsonAsync($"{MeetingsPath}/{meetingId}/private-notes", new { notes = "Remember to pitch autumn cases" })));

        // Seed 1 order for Bob from represented wholesaler (_wholesalerId) and 1 order from another wholesaler.
        Guid bobMemberId = await MemberIdAsync(Bob);
        Guid otherWholesaler = Guid.NewGuid();
        Guid carolMemberId = await MemberIdAsync(Carol);
        Guid colleagueId = Guid.NewGuid();
        Guid outsiderId = Guid.NewGuid();
        DateTimeOffset now = Clock.GetUtcNow();
        await WithAsync<CoopMarket.Api.Modules.Ordering.Data.OrderingDbContext, int>(db =>
        {
            var matchOrder = new CoopMarket.Api.Modules.Ordering.Data.Order
            {
                Id = Guid.NewGuid(),
                CheckoutId = Guid.NewGuid(),
                BusinessId = _wholesalerId,
                SellerRole = CommerceRole.Wholesaler,
                BuyerId = bobMemberId,
                BuyerRole = CommerceRole.Retailer,
                Status = CoopMarket.Api.Modules.Ordering.Data.OrderStatus.Completed,
                PlacedAtUtc = now.AddDays(-10),
                Seller = new CoopMarket.Api.Modules.Ordering.Data.Party { Name = "Emerald Growers" },
                Buyer = new CoopMarket.Api.Modules.Ordering.Data.Party { Name = "Cobh Corner Shop" },
                Goods = 50m, Net = 50m, Vat = 11.50m, Total = 61.50m,
                Lines = [new CoopMarket.Api.Modules.Ordering.Data.OrderLine { OrderId = Guid.Empty, Position = 0, ProductId = _productId, Name = "Organic Apples", Sku = "APP-1", Unit = "case", Quantity = 5, UnitPrice = 10m, Total = 50m }],
                Invoice = new CoopMarket.Api.Modules.Ordering.Data.Invoice { BusinessId = _wholesalerId, BuyerId = bobMemberId, Number = 9001, IssuedOn = DateOnly.FromDateTime(now.UtcDateTime), DueOn = DateOnly.FromDateTime(now.UtcDateTime), LateAfter = DateOnly.FromDateTime(now.UtcDateTime), Total = 61.50m, Status = CoopMarket.Api.Modules.Ordering.Data.InvoiceStatus.Paid }
            };
            matchOrder.Lines[0] = new CoopMarket.Api.Modules.Ordering.Data.OrderLine { OrderId = matchOrder.Id, Position = 0, ProductId = _productId, Name = "Organic Apples", Sku = "APP-1", Unit = "case", Quantity = 5, UnitPrice = 10m, Total = 50m };
            matchOrder.Invoice.GetType().GetProperty("OrderId")!.SetValue(matchOrder.Invoice, matchOrder.Id);

            var otherOrder = new CoopMarket.Api.Modules.Ordering.Data.Order
            {
                Id = Guid.NewGuid(),
                CheckoutId = Guid.NewGuid(),
                BusinessId = otherWholesaler,
                SellerRole = CommerceRole.Wholesaler,
                BuyerId = bobMemberId,
                BuyerRole = CommerceRole.Retailer,
                Status = CoopMarket.Api.Modules.Ordering.Data.OrderStatus.Completed,
                PlacedAtUtc = now.AddDays(-5),
                Seller = new CoopMarket.Api.Modules.Ordering.Data.Party { Name = "Rival Wholesaler" },
                Buyer = new CoopMarket.Api.Modules.Ordering.Data.Party { Name = "Cobh Corner Shop" },
                Goods = 99m, Net = 99m, Vat = 0m, Total = 99m,
                Invoice = new CoopMarket.Api.Modules.Ordering.Data.Invoice { BusinessId = otherWholesaler, BuyerId = bobMemberId, Number = 9002, IssuedOn = DateOnly.FromDateTime(now.UtcDateTime), DueOn = DateOnly.FromDateTime(now.UtcDateTime), LateAfter = DateOnly.FromDateTime(now.UtcDateTime), Total = 99m, Status = CoopMarket.Api.Modules.Ordering.Data.InvoiceStatus.Paid }
            };
            otherOrder.Invoice.GetType().GetProperty("OrderId")!.SetValue(otherOrder.Invoice, otherOrder.Id);
            db.Orders.AddRange(matchOrder, otherOrder);
            return db.SaveChangesAsync();
        });

        // Seed a colleague profile ("Dan Murphy") and a log for the SAME wholesaler, plus a log for a DIFFERENT wholesaler.
        await WithAsync<CoopMarket.Api.Modules.Members.Data.MembersDbContext, int>(db =>
        {
            db.Members.Add(new CoopMarket.Api.Modules.Members.Data.Member
            {
                Id = colleagueId,
                AccountId = $"colleague-{Guid.NewGuid():N}",
                DisplayName = "Dan Murphy",
                JoinedAtUtc = now.AddMonths(-6)
            });
            return db.SaveChangesAsync();
        });
        await WithAsync<CommerceDbContext, int>(db =>
        {
            Guid m1 = Guid.NewGuid();
            Guid m2 = Guid.NewGuid();
            db.MeetingRequests.AddRange(
                new MeetingRequest
                {
                    Id = m1, SalespersonMemberId = colleagueId, WholesalerBusinessId = _wholesalerId,
                    RetailerBusinessId = _retailerId, RetailerMemberId = bobMemberId,
                    ProposedStartUtc = now.AddDays(-20), DurationMinutes = 30, LocationType = MeetingLocationType.InPerson,
                    Agenda = "Colleague visit", Status = MeetingStatus.Completed, ProposedByMemberId = colleagueId,
                    CreatedAtUtc = now.AddDays(-21), UpdatedAtUtc = now.AddDays(-20)
                },
                new MeetingRequest
                {
                    Id = m2, SalespersonMemberId = outsiderId, WholesalerBusinessId = otherWholesaler,
                    RetailerBusinessId = _retailerId, RetailerMemberId = bobMemberId,
                    ProposedStartUtc = now.AddDays(-15), DurationMinutes = 30, LocationType = MeetingLocationType.Virtual,
                    Agenda = "Rival visit", Status = MeetingStatus.Completed, ProposedByMemberId = outsiderId,
                    CreatedAtUtc = now.AddDays(-16), UpdatedAtUtc = now.AddDays(-15)
                });
            db.PostMeetingLogs.AddRange(
                new PostMeetingLog
                {
                    Id = Guid.NewGuid(), MeetingRequestId = m1, WholesalerBusinessId = _wholesalerId,
                    RetailerBusinessId = _retailerId, SalespersonMemberId = colleagueId,
                    AttendanceOutcome = MeetingAttendanceOutcome.Completed, OverallResult = MeetingOverallResult.Positive,
                    Notes = "Team shared note", CreatedAtUtc = now.AddDays(-20), UpdatedAtUtc = now.AddDays(-20),
                    ReadOnlyAfterUtc = now.AddDays(-13)
                },
                new PostMeetingLog
                {
                    Id = Guid.NewGuid(), MeetingRequestId = m2, WholesalerBusinessId = otherWholesaler,
                    RetailerBusinessId = _retailerId, SalespersonMemberId = outsiderId,
                    AttendanceOutcome = MeetingAttendanceOutcome.Completed, OverallResult = MeetingOverallResult.Negative,
                    Notes = "Secret rival note", CreatedAtUtc = now.AddDays(-15), UpdatedAtUtc = now.AddDays(-15),
                    ReadOnlyAfterUtc = now.AddDays(-8)
                });
            return db.SaveChangesAsync();
        });

        // Carol's briefing: scoped strictly to Emerald Growers, shows Dan's first name + role ONLY, shows Carol's private notes.
        JsonElement briefing = await Carol.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/{meetingId}/briefing");
        Assert.False(briefing.GetProperty("isNewProspect").GetBoolean());
        var onlyOrder = Assert.Single(briefing.GetProperty("purchaseHistory").EnumerateArray());
        Assert.Equal(61.50m, onlyOrder.GetProperty("total").GetDecimal());
        var onlyLog = Assert.Single(briefing.GetProperty("teamLogs").EnumerateArray());
        Assert.Equal("Dan", onlyLog.GetProperty("authorFirstName").GetString());
        Assert.Equal("Salesperson", onlyLog.GetProperty("authorRole").GetString());
        Assert.Equal("Team shared note", onlyLog.GetProperty("notes").GetString());
        Assert.DoesNotContain("Murphy", briefing.ToString());
        Assert.DoesNotContain("Secret rival note", briefing.ToString());
        Assert.Equal("Remember to pitch autumn cases", briefing.GetProperty("privatePrepNotes").GetString());

        // Another salesperson (Alice switched to Salesperson) gets 403 accessing Carol's briefing or private notes.
        await GrantRoleAsync(Alice, "Salesperson");
        SwitchTo(Alice, "Salesperson");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.GetAsync($"{MeetingsPath}/{meetingId}/briefing")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(
            Alice.PutAsJsonAsync($"{MeetingsPath}/{meetingId}/private-notes", new { notes = "Sneak" })));
    }

    private async Task<Guid> SendMeetingAsync(DateTimeOffset start, string agenda, Guid[] productIds)
    {
        SwitchTo(Carol, "Salesperson");
        using HttpResponseMessage resp = await Carol.PostAsJsonAsync(MeetingsPath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = start,
            durationMinutes = 30,
            locationType = "InPerson",
            agenda,
            productIds
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> MemberIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me")).GetProperty("memberId").GetGuid();

    private async Task GrantRoleAsync(HttpClient client, string role)
    {
        JsonElement me = await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me");
        List<string> roles = [.. me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!)];
        if (!roles.Contains(role, StringComparer.OrdinalIgnoreCase))
            roles.Add(role);
        using HttpResponseMessage resp = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new
        {
            roles,
            defaultRole = roles[0]
        });
        resp.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Should_SendStructuredProductOutreach_EnforceAffiliation_AndFlagUnavailableProducts()
    {
        // Unaffiliated salesperson cannot share product.
        SwitchTo(Carol, "Salesperson");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.PostAsJsonAsync($"{MeetingsPath}/outreach", new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            productId = _productId,
            note = "Try before affiliation"
        })));

        // Affiliate Carol with Alice's wholesaler and share the active product.
        await AffiliateAsync(Carol, Alice, _wholesalerId);
        SwitchTo(Carol, "Salesperson");
        Guid draftProductId = await SeedActiveProductAsync(Alice, _wholesalerId, "Hidden Draft Jam", "DRF-JAM-01", 9.99m);
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            await db.Products.Where(p => p.Id == draftProductId)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.State, ProductState.Draft));
            return 0;
        });

        // Draft/inactive product rejected.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Carol.PostAsJsonAsync($"{MeetingsPath}/outreach", new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            productId = draftProductId,
            note = "Not active"
        })));

        // Product from a different wholesaler rejected.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Carol.PostAsJsonAsync($"{MeetingsPath}/outreach", new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            productId = _otherProductId,
            note = "Wrong wholesaler"
        })));

        using HttpResponseMessage created = await Carol.PostAsJsonAsync($"{MeetingsPath}/outreach", new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            productId = _productId,
            note = "Great margin for autumn displays"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement sent = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(_productId, sent.GetProperty("productId").GetGuid());
        Assert.True(sent.GetProperty("isAvailable").GetBoolean());
        Assert.NotEqual(Guid.Empty, sent.GetProperty("imageId").GetGuid());
        Assert.True(sent.GetProperty("retailerUnitPrice").GetDecimal() > 0);

        // Retailer receives alert and sees outreach message.
        Assert.Contains(await AlertsAsync(Bob), a => Read(a).Item1 == "ProductProposedToRetailer");
        SwitchTo(Bob, "Retailer");
        JsonElement retailerList = await Bob.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/outreach");
        JsonElement item = Assert.Single(retailerList.GetProperty("items").EnumerateArray());
        Assert.Equal("Organic Apples", item.GetProperty("productName").GetString());
        Assert.True(item.GetProperty("isAvailable").GetBoolean());
        Assert.Equal("Great margin for autumn displays", item.GetProperty("note").GetString());

        // Deactivate the product -> live availability flips to false while retaining snapshot.
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            await db.Products.Where(p => p.Id == _productId)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.Available, 0));
            return 0;
        });
        JsonElement afterUnavailable = await Bob.GetFromJsonAsync<JsonElement>($"{MeetingsPath}/outreach");
        JsonElement updatedItem = Assert.Single(afterUnavailable.GetProperty("items").EnumerateArray());
        Assert.Equal("Organic Apples", updatedItem.GetProperty("productName").GetString());
        Assert.False(updatedItem.GetProperty("isAvailable").GetBoolean());
    }

    private void SwitchTo(HttpClient client, string role)
    {
        client.DefaultRequestHeaders.Remove("X-Commerce-Role");
        client.DefaultRequestHeaders.Add("X-Commerce-Role", role);
    }

    private async Task<Guid> SaveCompleteBusinessAsync(HttpClient client, string name, string place, string vat)
    {
        string role = name.Contains("Shop") ? "Retailer" : "Wholesaler";
        SwitchTo(client, role);
        using HttpResponseMessage resp = await client.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name,
            contactEmail = $"{name.Replace(" ", "").ToLowerInvariant()}@example.ie",
            isNotVatRegistered = false,
            vatNumber = vat,
            addressLine1 = "1 Main Street",
            place,
            postcode = "T12 AB34",
            phone = "021 555 0100"
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task AffiliateAsync(HttpClient salesperson, HttpClient wholesaler, Guid businessId)
    {
        Guid affiliationId = Guid.NewGuid();
        SwitchTo(salesperson, "Salesperson");
        using HttpResponseMessage req = await salesperson.PutAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}", new
        {
            businessId,
            note = "Ready to sell"
        });
        req.EnsureSuccessStatusCode();
        SwitchTo(wholesaler, "Wholesaler");
        using HttpResponseMessage dec = await wholesaler.PostAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}/decision", new
        {
            accept = true
        });
        dec.EnsureSuccessStatusCode();
    }

    private async Task<Guid> SeedActiveProductAsync(HttpClient owner, Guid businessId, string name, string sku, decimal price)
    {
        Guid productId = Guid.NewGuid();
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Guid? existingCategoryId = await db.Categories.AsNoTracking()
                .OrderBy(c => c.Name)
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync();
            Guid categoryId;
            if (existingCategoryId is { } found)
            {
                categoryId = found;
            }
            else
            {
                categoryId = Guid.NewGuid();
                db.Categories.Add(new Category { Id = categoryId, Name = "Produce" });
            }
            var product = new Product
            {
                Id = productId,
                BusinessId = businessId,
                SellerRole = CommerceRole.Wholesaler,
                Name = name,
                Description = $"{name} description",
                Sku = sku,
                Unit = "case",
                MinimumOrderQuantity = 1,
                CategoryId = categoryId,
                State = ProductState.Active,
                CreatedAtUtc = Clock.GetUtcNow(),
                PublishedAtUtc = Clock.GetUtcNow(),
                Available = 25,
                UnitPrice = price,
                VatRate = 23m
            };
            product.Images.Add(new ProductImage { Id = Guid.NewGuid(), ProductId = productId, Position = 0, Content = [1, 2, 3] });
            db.Products.Add(product);
            return await db.SaveChangesAsync();
        });
        return productId;
    }
}
