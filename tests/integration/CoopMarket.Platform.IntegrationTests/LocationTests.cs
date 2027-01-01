using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers US-132 Trade Locations and primary Salesperson assignment against SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class LocationTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string WholesalerLocationsPath = "/api/v1/commerce/locations";
    private Guid _wholesalerId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await GrantRoleAsync(Alice, "Wholesaler");
        await GrantRoleAsync(Carol, "Salesperson");
        _wholesalerId = await SaveCompleteBusinessAsync(Alice, "Alpha Wholesaler", "Cobh, Co. Cork", "IE1234567T");
    }

    [Fact]
    public async Task Should_CreateLocation_AssignReplacePrimary_FlagOutOfTerritory_AndRejectUnaffiliated()
    {
        HttpClient secondRep = await SignInAsync("rep2", "Rep Two");
        await GrantRoleAsync(secondRep, "Salesperson");
        Guid carolId = await MemberIdAsync(Carol);
        Guid rep2Id = await MemberIdAsync(secondRep);

        // Create location in Kerry (Carol will only have Cork territory).
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage locResp = await Alice.PostAsJsonAsync(WholesalerLocationsPath, new
        {
            name = "Killarney Corner Store",
            addressLine1 = "12 High Street",
            town = "Killarney",
            county = "Kerry",
            postcode = "V93 AB12",
            contactName = "Nora",
            contactPhone = "064 555 0100"
        });
        Assert.Equal(HttpStatusCode.Created, locResp.StatusCode);
        JsonElement created = await locResp.Content.ReadFromJsonAsync<JsonElement>();
        Guid locationId = created.GetProperty("id").GetGuid();

        // Unaffiliated salesperson rejected.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Alice.PutAsJsonAsync(
            $"{WholesalerLocationsPath}/{locationId}/primary-salesperson", new { salespersonMemberId = carolId })));

        // Affiliate Carol & secondRep, assign Carol to Cork territory only.
        await AffiliateAsync(Carol, Alice, _wholesalerId);
        await AffiliateAsync(secondRep, Alice, _wholesalerId);

        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage tResp = await Alice.PostAsJsonAsync("/api/v1/commerce/territories", new
        {
            name = "Cork Metro",
            counties = new[] { "Cork" }
        });
        Guid corkTerritoryId = (await tResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"/api/v1/commerce/territories/{corkTerritoryId}/assignments", new { salespersonMemberId = carolId })));

        // Out-of-territory primary assignment permitted & flagged.
        using HttpResponseMessage assignResp = await Alice.PutAsJsonAsync(
            $"{WholesalerLocationsPath}/{locationId}/primary-salesperson", new { salespersonMemberId = carolId });
        Assert.Equal(HttpStatusCode.OK, assignResp.StatusCode);
        JsonElement assigned = await assignResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(carolId, assigned.GetProperty("primarySalespersonMemberId").GetGuid());
        Assert.True(assigned.GetProperty("isPrimaryOutOfTerritory").GetBoolean());
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "LocationPrimaryAssigned");

        // Replace primary with secondRep -> Carol gets unassigned alert, secondRep gets assigned alert.
        using HttpResponseMessage replaceResp = await Alice.PutAsJsonAsync(
            $"{WholesalerLocationsPath}/{locationId}/primary-salesperson", new { salespersonMemberId = rep2Id });
        Assert.Equal(HttpStatusCode.OK, replaceResp.StatusCode);
        Assert.Equal(rep2Id, (await replaceResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("primarySalespersonMemberId").GetGuid());
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "LocationPrimaryUnassigned");
        Assert.Contains(await AlertsAsync(secondRep), a => Read(a).Item1 == "LocationPrimaryAssigned");
    }

    [Fact]
    public async Task Should_AllowSalespersonSelfManagement_FlagOutOfTerritory_AndWarnOnAdminAssignedRemoval()
    {
        await GrantRoleAsync(Bob, "Wholesaler");
        Guid betaId = await SaveCompleteBusinessAsync(Bob, "Beta Wholesaler", "Cobh, Co. Cork", "IE1234567WA");
        Guid carolId = await MemberIdAsync(Carol);

        // Alice creates an in-territory (Cork) and out-of-territory (Kerry) location; Bob creates an unaffiliated one.
        SwitchTo(Alice, "Wholesaler");
        Guid corkLocId = await CreateLocationAsync(Alice, "Cork Harbour Grocer", "Cork");
        Guid kerryLocId = await CreateLocationAsync(Alice, "Tralee Market", "Kerry");

        SwitchTo(Bob, "Wholesaler");
        Guid betaLocId = await CreateLocationAsync(Bob, "Unaffiliated Store", "Cork");

        // Affiliate Carol with Alice only and assign Cork territory.
        await AffiliateAsync(Carol, Alice, _wholesalerId);
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage tResp = await Alice.PostAsJsonAsync("/api/v1/commerce/territories", new
        {
            name = "Cork Primary",
            counties = new[] { "Cork" }
        });
        Guid corkTerritoryId = (await tResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"/api/v1/commerce/territories/{corkTerritoryId}/assignments", new { salespersonMemberId = carolId })));

        // Search returns only Alice's locations (never Bob's unaffiliated store).
        SwitchTo(Carol, "Salesperson");
        JsonElement search = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/locations/search");
        Guid[] foundIds = [.. search.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
        Assert.Contains(corkLocId, foundIds);
        Assert.Contains(kerryLocId, foundIds);
        Assert.DoesNotContain(betaLocId, foundIds);

        // Self-assign in-territory -> LocationSelfAssigned alert.
        using HttpResponseMessage addIn = await Carol.PostAsJsonAsync($"/api/v1/locations/mine/{corkLocId}", new { });
        Assert.Equal(HttpStatusCode.Created, addIn.StatusCode);
        Assert.False((await addIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isOutsidePrimaryTerritory").GetBoolean());
        Assert.Contains(await AlertsAsync(Alice), a => Read(a).Item1 == "LocationSelfAssigned");

        // Self-assign out-of-territory -> permitted, flagged, LocationSelfAssignedOutOfTerritory alert.
        using HttpResponseMessage addOot = await Carol.PostAsJsonAsync($"/api/v1/locations/mine/{kerryLocId}", new { });
        Assert.Equal(HttpStatusCode.Created, addOot.StatusCode);
        Assert.True((await addOot.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isOutsidePrimaryTerritory").GetBoolean());
        Assert.Contains(await AlertsAsync(Alice), a => Read(a).Item1 == "LocationSelfAssignedOutOfTerritory");

        // Remove self-assigned location -> 204 + alert.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Carol.DeleteAsync($"/api/v1/locations/mine/{kerryLocId}")));
        Assert.Contains(await AlertsAsync(Alice), a => Read(a).Item1 == "LocationAssignmentRemovedBySalesperson");

        // Admin assigns Kerry location -> removing without confirm returns 409 warning; with confirm succeeds.
        SwitchTo(Alice, "Wholesaler");
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Alice.PutAsJsonAsync(
            $"{WholesalerLocationsPath}/{kerryLocId}/primary-salesperson", new { salespersonMemberId = carolId })));

        SwitchTo(Carol, "Salesperson");
        using HttpResponseMessage warnResp = await Carol.DeleteAsync($"/api/v1/locations/mine/{kerryLocId}");
        Assert.Equal(HttpStatusCode.Conflict, warnResp.StatusCode);
        Assert.True((await warnResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requiresAdminWarning").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Carol.DeleteAsync($"/api/v1/locations/mine/{kerryLocId}?confirmAdminAssigned=true")));
    }

    [Fact]
    public async Task Should_CombineAssignedAndTerritoryLocationsAcrossWholesalers_AndFilterByNameCountyOrEircode()
    {
        await GrantRoleAsync(Bob, "Wholesaler");
        Guid betaId = await SaveCompleteBusinessAsync(Bob, "Beta Wholesaler", "Cobh, Co. Cork", "IE1234567WA");
        Guid carolId = await MemberIdAsync(Carol);

        await AffiliateAsync(Carol, Alice, _wholesalerId);
        await AffiliateAsync(Carol, Bob, betaId);

        // Assign Carol to Cork territory for Alice only.
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage tResp = await Alice.PostAsJsonAsync("/api/v1/commerce/territories", new
        {
            name = "Cork Metro",
            counties = new[] { "Cork" }
        });
        Guid corkTerritoryId = (await tResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"/api/v1/commerce/territories/{corkTerritoryId}/assignments", new { salespersonMemberId = carolId })));

        // Alice: Cork territory-derived location + Kerry Admin-assigned (OOT).
        Guid corkLocId = await CreateLocationAsync(Alice, "Harbour Deli", "Cork");
        using HttpResponseMessage kerryResp = await Alice.PostAsJsonAsync(WholesalerLocationsPath, new
        {
            name = "Killarney Shop",
            addressLine1 = "5 Main St",
            town = "Killarney",
            county = "Kerry",
            postcode = "V93 XY12",
            primarySalespersonMemberId = carolId
        });
        Guid kerryLocId = (await kerryResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Bob: Self-assigned location in Galway (OOT for Bob).
        SwitchTo(Bob, "Wholesaler");
        Guid galwayLocId = await CreateLocationAsync(Bob, "Galway Bay Store", "Galway");
        SwitchTo(Carol, "Salesperson");
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Carol.PostAsJsonAsync($"/api/v1/locations/mine/{galwayLocId}", new { })));

        // Combined My Locations view shows all 3 (1 inside, 2 outside).
        JsonElement mine = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/locations/mine");
        Assert.Equal(3, mine.GetProperty("locations").GetArrayLength());
        Assert.Equal(1, mine.GetProperty("insideBoundaryCount").GetInt32());
        Assert.Equal(2, mine.GetProperty("outsideBoundaryCount").GetInt32());
        Assert.Single(mine.GetProperty("territoryBoundaries").EnumerateArray());

        // Filter by Eircode returns Killarney Shop only.
        JsonElement filtered = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/locations/mine?query=V93");
        JsonElement only = Assert.Single(filtered.GetProperty("locations").EnumerateArray());
        Assert.Equal(kerryLocId, only.GetProperty("id").GetGuid());

        // Remove Cork territory -> territory-derived Cork location disappears, explicitly Admin-assigned Kerry location stays!
        SwitchTo(Alice, "Wholesaler");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.DeleteAsync($"/api/v1/commerce/territories/{corkTerritoryId}/assignments/{carolId}")));

        SwitchTo(Carol, "Salesperson");
        JsonElement afterRemove = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/locations/mine");
        Guid[] remainingIds = [.. afterRemove.GetProperty("locations").EnumerateArray().Select(l => l.GetProperty("id").GetGuid())];
        Assert.DoesNotContain(corkLocId, remainingIds);
        Assert.Contains(kerryLocId, remainingIds);
        Assert.Contains(galwayLocId, remainingIds);
    }

    [Fact]
    public async Task Should_LogVisits_UpdateLastVisited_FlagOutOfTerritoryInReport_AndLinkOrder()
    {
        Guid carolId = await MemberIdAsync(Carol);
        await AffiliateAsync(Carol, Alice, _wholesalerId);

        // Assign Carol to Cork territory only.
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage tResp = await Alice.PostAsJsonAsync("/api/v1/commerce/territories", new
        {
            name = "Cork Metro",
            counties = new[] { "Cork" }
        });
        Guid corkTerritoryId = (await tResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"/api/v1/commerce/territories/{corkTerritoryId}/assignments", new { salespersonMemberId = carolId })));

        Guid kerryLocId = await CreateLocationAsync(Alice, "Kenmare Farm Shop", "Kerry");

        // Log NoOrder visit to out-of-territory Kerry location.
        SwitchTo(Carol, "Salesperson");
        DateTimeOffset visitedAt = Clock.GetUtcNow().AddHours(-1);
        using HttpResponseMessage visitResp = await Carol.PostAsJsonAsync($"/api/v1/locations/{kerryLocId}/visits", new
        {
            visitedAtUtc = visitedAt,
            outcome = "NoOrder",
            notes = "Introduced spring catalogue"
        });
        Assert.Equal(HttpStatusCode.Created, visitResp.StatusCode);
        JsonElement visit = await visitResp.Content.ReadFromJsonAsync<JsonElement>();
        Guid visitId = visit.GetProperty("id").GetGuid();
        Assert.True(visit.GetProperty("isOutOfTerritory").GetBoolean());
        Assert.Equal("NoOrder", visit.GetProperty("outcome").GetString());

        // LastVisitedAtUtc updated immediately.
        JsonElement history = await Carol.GetFromJsonAsync<JsonElement>($"/api/v1/locations/{kerryLocId}/visits");
        Assert.NotEqual(JsonValueKind.Null, history.GetProperty("location").GetProperty("lastVisitedAtUtc").ValueKind);
        Assert.Single(history.GetProperty("visits").EnumerateArray());

        // Surfaces immediately in US-133 Out-of-Territory Report.
        SwitchTo(Alice, "Wholesaler");
        JsonElement ootReport = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/commerce/reports/out-of-territory");
        Assert.True(ootReport.GetProperty("hasActivity").GetBoolean());
        Assert.Contains(ootReport.GetProperty("visits").EnumerateArray(),
            v => v.GetProperty("visitId").GetGuid() == visitId);

        // Link an order to the visit -> outcome auto-updates to OrderPlaced.
        Guid orderId = Guid.NewGuid();
        SwitchTo(Carol, "Salesperson");
        using HttpResponseMessage linkResp = await Carol.PostAsJsonAsync(
            $"/api/v1/locations/{kerryLocId}/visits/{visitId}/link-order", new { orderId });
        Assert.Equal(HttpStatusCode.OK, linkResp.StatusCode);
        JsonElement linked = await linkResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("OrderPlaced", linked.GetProperty("outcome").GetString());
        Assert.Equal(orderId, linked.GetProperty("linkedOrderId").GetGuid());
    }

    private async Task<Guid> CreateLocationAsync(HttpClient client, string name, string county)
    {
        using HttpResponseMessage resp = await client.PostAsJsonAsync(WholesalerLocationsPath, new
        {
            name,
            addressLine1 = "1 Main Street",
            town = county == "Cork" ? "Cobh" : "Tralee",
            county
        });
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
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

    private async Task<Guid> SaveCompleteBusinessAsync(HttpClient client, string name, string place, string vat)
    {
        SwitchTo(client, "Wholesaler");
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
            note = "Location rep"
        });
        req.EnsureSuccessStatusCode();
        SwitchTo(wholesaler, "Wholesaler");
        using HttpResponseMessage dec = await wholesaler.PostAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}/decision", new
        {
            accept = true
        });
        dec.EnsureSuccessStatusCode();
    }
}
