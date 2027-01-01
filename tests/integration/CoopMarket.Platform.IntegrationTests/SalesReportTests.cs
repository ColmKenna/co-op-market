using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers US-129 Wholesaler sales team activity reports, isolation, coaching notes, and CSV export.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SalesReportTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string ReportsPath = "/api/v1/commerce/reports/sales-team";
    private Guid _wholesalerAId;
    private Guid _wholesalerBId;
    private Guid _retailerId;
    private Guid _productAId;
    private Guid _productBId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await GrantRoleAsync(Alice, "Wholesaler");
        await GrantRoleAsync(Bob, "Wholesaler");
        await GrantRoleAsync(Bob, "Retailer");
        await GrantRoleAsync(Carol, "Salesperson");

        _wholesalerAId = await SaveCompleteBusinessAsync(Alice, "Wholesaler Alpha", "Wholesaler", "Cobh, Co. Cork", "IE1234567T");
        _retailerId = await SaveCompleteBusinessAsync(Bob, "Bob Retail Shop", "Retailer", "Cobh, Co. Cork", "IE1234567WA");
        _wholesalerBId = _retailerId;
        _productAId = await SeedActiveProductAsync(_wholesalerAId, "Alpha Cider", "ALP-1", 12m);
        _productBId = await SeedActiveProductAsync(_wholesalerBId, "Secret Beta Tea", "BET-1", 8m);

        await AffiliateAsync(Carol, Alice, _wholesalerAId);
        await AffiliateAsync(Carol, Bob, _wholesalerBId);
    }

    [Fact]
    public async Task Should_IsolateReportsByWholesaler_FlagMissingLogs_SavePrivateNotes_AndExportCsv()
    {
        Guid carolId = await MemberIdAsync(Carol);
        DateTimeOffset now = Clock.GetUtcNow();

        // Carol sends meeting for Wholesaler A (product A) and meeting for Wholesaler B (product B).
        SwitchTo(Carol, "Salesperson");
        using HttpResponseMessage mA = await Carol.PostAsJsonAsync("/api/v1/meetings", new
        {
            wholesalerBusinessId = _wholesalerAId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = now.AddDays(1),
            durationMinutes = 30,
            locationType = "InPerson",
            agenda = "Alpha tasting",
            productIds = new[] { _productAId }
        });
        mA.EnsureSuccessStatusCode();
        Guid meetingAId = (await mA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Seed Wholesaler B activity directly (Bob cannot send a meeting to his own retailer business).
        await WithAsync<CommerceDbContext, int>(async db =>
        {
            db.MeetingRequests.Add(new MeetingRequest
            {
                Id = Guid.NewGuid(),
                SalespersonMemberId = carolId,
                WholesalerBusinessId = _wholesalerBId,
                RetailerBusinessId = Guid.NewGuid(),
                RetailerMemberId = Guid.NewGuid(),
                ProposedStartUtc = now,
                DurationMinutes = 30,
                LocationType = MeetingLocationType.Virtual,
                Agenda = "Secret Beta agenda",
                Status = MeetingStatus.AwaitingLog,
                ProposedByMemberId = carolId,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            db.ProductOutreachMessages.Add(new ProductOutreachMessage
            {
                Id = Guid.NewGuid(),
                SalespersonMemberId = carolId,
                WholesalerBusinessId = _wholesalerBId,
                RetailerBusinessId = Guid.NewGuid(),
                RetailerMemberId = Guid.NewGuid(),
                ProductId = _productBId,
                ProductName = "Secret Beta Tea",
                SentAtUtc = now
            });
            return await db.SaveChangesAsync();
        });

        // Mark Wholesaler A meeting as AwaitingLog (unlogged elapsed meeting).
        await WithAsync<CommerceDbContext, int>(async db =>
        {
            await db.MeetingRequests.Where(m => m.Id == meetingAId)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(m => m.Status, MeetingStatus.AwaitingLog)
                    .SetProperty(m => m.ProposedStartUtc, now.AddHours(-2)));
            return 0;
        });

        // Wholesaler A sees only Alpha Cider and 1 meeting (NOT Secret Beta Tea / Wholesaler B meeting).
        SwitchTo(Alice, "Wholesaler");
        JsonElement report = await Alice.GetFromJsonAsync<JsonElement>(ReportsPath);
        Assert.Equal(1, report.GetProperty("meetingsRequested").GetInt32());
        Assert.Contains(report.GetProperty("topProducts").EnumerateArray(),
            p => p.GetProperty("productName").GetString() == "Alpha Cider");
        Assert.DoesNotContain(report.GetProperty("topProducts").EnumerateArray(),
            p => p.GetProperty("productName").GetString() == "Secret Beta Tea");

        // Attention Required flags Carol for missing log.
        JsonElement attention = Assert.Single(report.GetProperty("attentionRequired").EnumerateArray());
        Assert.Equal(carolId, attention.GetProperty("salespersonMemberId").GetGuid());
        Assert.Equal(1, attention.GetProperty("missingLogCount").GetInt32());

        // Territory coverage highlights Cork active and other counties zero activity.
        JsonElement cork = report.GetProperty("territoryCoverage").EnumerateArray()
            .Single(c => c.GetProperty("county").GetString() == "Cork");
        Assert.False(cork.GetProperty("hasZeroActivity").GetBoolean());
        JsonElement donegal = report.GetProperty("territoryCoverage").EnumerateArray()
            .Single(c => c.GetProperty("county").GetString() == "Donegal");
        Assert.True(donegal.GetProperty("hasZeroActivity").GetBoolean());

        // Private coaching note saved by Wholesaler A; salesperson cannot access report endpoint.
        using HttpResponseMessage noteResp = await Alice.PostAsJsonAsync(
            $"{ReportsPath}/{carolId}/coaching-notes", new { note = "Follow up on Cork displays" });
        Assert.Equal(HttpStatusCode.Created, noteResp.StatusCode);

        JsonElement drillDown = await Alice.GetFromJsonAsync<JsonElement>($"{ReportsPath}/{carolId}");
        Assert.Single(drillDown.GetProperty("coachingNotes").EnumerateArray());
        Assert.Equal("Follow up on Cork displays",
            drillDown.GetProperty("coachingNotes")[0].GetProperty("note").GetString());

        SwitchTo(Carol, "Salesperson");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.GetAsync($"{ReportsPath}/{carolId}")));

        // CSV export succeeds with text/csv.
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage csvResp = await Alice.GetAsync($"{ReportsPath}/export");
        Assert.Equal(HttpStatusCode.OK, csvResp.StatusCode);
        Assert.Equal("text/csv", csvResp.Content.Headers.ContentType?.MediaType);
        string csv = await csvResp.Content.ReadAsStringAsync();
        Assert.Contains("Salesperson,ActiveAffiliation,MeetingsRequested", csv);
    }

    [Fact]
    public async Task Should_ReportOutOfTerritoryVisitsAndOrders_WithPrimaryTerritory_AndExportCsv()
    {
        const string ootPath = "/api/v1/commerce/reports/out-of-territory";
        Guid carolId = await MemberIdAsync(Carol);
        DateTimeOffset now = Clock.GetUtcNow();

        // Initially zero OOT activity.
        SwitchTo(Alice, "Wholesaler");
        JsonElement empty = await Alice.GetFromJsonAsync<JsonElement>(ootPath);
        Assert.False(empty.GetProperty("hasActivity").GetBoolean());

        // Assign Carol to Cork territory only.
        using HttpResponseMessage tResp = await Alice.PostAsJsonAsync("/api/v1/commerce/territories", new
        {
            name = "Cork Metro",
            counties = new[] { "Cork" }
        });
        Guid corkTerritoryId = (await tResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"/api/v1/commerce/territories/{corkTerritoryId}/assignments", new { salespersonMemberId = carolId })));

        // Create location in Kerry (outside Cork) and one in Cork (inside).
        using HttpResponseMessage kerryResp = await Alice.PostAsJsonAsync("/api/v1/commerce/locations", new
        {
            name = "Dingle Pier Store",
            addressLine1 = "1 Pier Road",
            town = "Dingle",
            county = "Kerry",
            primarySalespersonMemberId = carolId
        });
        Guid kerryLocId = (await kerryResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using HttpResponseMessage corkResp = await Alice.PostAsJsonAsync("/api/v1/commerce/locations", new
        {
            name = "Cork City Shop",
            addressLine1 = "10 Patrick Street",
            town = "Cork",
            county = "Cork",
            primarySalespersonMemberId = carolId
        });
        Guid corkLocId = (await corkResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Seed 1 OOT visit and 1 in-territory visit.
        await WithAsync<CommerceDbContext, int>(async db =>
        {
            db.LocationVisits.AddRange(
                new LocationVisit
                {
                    Id = Guid.NewGuid(),
                    LocationId = kerryLocId,
                    WholesalerBusinessId = _wholesalerAId,
                    SalespersonMemberId = carolId,
                    VisitedAtUtc = now,
                    Outcome = VisitOutcome.NoOrder,
                    IsOutOfTerritory = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new LocationVisit
                {
                    Id = Guid.NewGuid(),
                    LocationId = corkLocId,
                    WholesalerBusinessId = _wholesalerAId,
                    SalespersonMemberId = carolId,
                    VisitedAtUtc = now,
                    Outcome = VisitOutcome.NoOrder,
                    IsOutOfTerritory = false,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            return await db.SaveChangesAsync();
        });

        JsonElement report = await Alice.GetFromJsonAsync<JsonElement>(ootPath);
        Assert.True(report.GetProperty("hasActivity").GetBoolean());
        JsonElement visit = Assert.Single(report.GetProperty("visits").EnumerateArray());
        Assert.Equal("Dingle Pier Store", visit.GetProperty("locationName").GetString());
        Assert.Equal("Kerry", visit.GetProperty("locationCounty").GetString());
        Assert.Contains(visit.GetProperty("assignedPrimaryTerritories").EnumerateArray(),
            e => e.GetString() == "Cork Metro");

        using HttpResponseMessage csvResp = await Alice.GetAsync($"{ootPath}/export");
        Assert.Equal(HttpStatusCode.OK, csvResp.StatusCode);
        Assert.Equal("text/csv", csvResp.Content.Headers.ContentType?.MediaType);
        string csv = await csvResp.Content.ReadAsStringAsync();
        Assert.Contains("Dingle Pier Store", csv);
        Assert.DoesNotContain("Cork City Shop", csv);
    }

    private async Task<Guid> MemberIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me")).GetProperty("memberId").GetGuid();

    private async Task GrantRoleAsync(HttpClient client, string role)
    {
        JsonElement profile = await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me");
        List<string> roles = [.. profile.GetProperty("roles").EnumerateArray().Select(e => e.GetString()!)];
        if (!roles.Contains(role, StringComparer.OrdinalIgnoreCase))
            roles.Add(role);
        using HttpResponseMessage resp = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new
        {
            roles,
            defaultRole = roles[0]
        });
        resp.EnsureSuccessStatusCode();
    }

    private void SwitchTo(HttpClient client, string role)
    {
        client.DefaultRequestHeaders.Remove("X-Commerce-Role");
        client.DefaultRequestHeaders.Add("X-Commerce-Role", role);
    }

    private async Task<Guid> SaveCompleteBusinessAsync(HttpClient client, string name, string role, string place, string vat)
    {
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
            note = "Report rep"
        });
        req.EnsureSuccessStatusCode();
        SwitchTo(wholesaler, "Wholesaler");
        using HttpResponseMessage dec = await wholesaler.PostAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}/decision", new
        {
            accept = true
        });
        dec.EnsureSuccessStatusCode();
    }

    private async Task<Guid> SeedActiveProductAsync(Guid businessId, string name, string sku, decimal price)
    {
        Guid productId = Guid.NewGuid();
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Guid? existingCategoryId = await db.Categories.AsNoTracking()
                .OrderBy(c => c.Name)
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync();
            Guid categoryId = existingCategoryId ?? Guid.NewGuid();
            if (existingCategoryId is null)
                db.Categories.Add(new Category { Id = categoryId, Name = "Produce" });

            db.Products.Add(new Product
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
            });
            return await db.SaveChangesAsync();
        });
        return productId;
    }
}
