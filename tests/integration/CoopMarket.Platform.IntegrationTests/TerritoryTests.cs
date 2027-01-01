using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers US-130 creating, editing, and deactivating Wholesaler sales territories against SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class TerritoryTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string TerritoriesPath = "/api/v1/commerce/territories";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await GrantRoleAsync(Alice, "Wholesaler");
        await GrantRoleAsync(Bob, "Wholesaler");
        await GrantRoleAsync(Carol, "Salesperson");

        await SaveCompleteBusinessAsync(Alice, "Alpha Wholesaler", "Cobh, Co. Cork", "IE1234567T");
        await SaveCompleteBusinessAsync(Bob, "Beta Wholesaler", "Cobh, Co. Cork", "IE1234567WA");
    }

    [Fact]
    public async Task Should_Create_EnforceUniqueName_Edit_Deactivate_AndIsolateTerritories()
    {
        SwitchTo(Alice, "Wholesaler");

        // Must include at least 1 valid county.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Alice.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "Munster",
            description = "South west",
            counties = Array.Empty<string>()
        })));

        // Valid create.
        using HttpResponseMessage createResp = await Alice.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "Munster South",
            description = "Cork and Kerry stores",
            counties = new[] { "cork", "Kerry" }
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        JsonElement created = await createResp.Content.ReadFromJsonAsync<JsonElement>();
        Guid territoryId = created.GetProperty("id").GetGuid();
        Assert.True(created.GetProperty("isActive").GetBoolean());
        Assert.Equal(["Cork", "Kerry"],
            created.GetProperty("counties").EnumerateArray().Select(c => c.GetString()!).ToArray());

        // Duplicate name (case-insensitive) rejected for same Wholesaler.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Alice.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "munster south",
            counties = new[] { "Clare" }
        })));

        // Different Wholesaler can use the same name and cannot edit Alice's territory.
        SwitchTo(Bob, "Wholesaler");
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Bob.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "Munster South",
            counties = new[] { "Galway" }
        })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Bob.PutAsJsonAsync($"{TerritoriesPath}/{territoryId}", new
        {
            name = "Hijacked",
            counties = new[] { "Galway" }
        })));

        // Edit counties.
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage editResp = await Alice.PutAsJsonAsync($"{TerritoriesPath}/{territoryId}", new
        {
            name = "Munster South East",
            description = "Updated coverage",
            counties = new[] { "Cork", "Waterford" }
        });
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
        JsonElement edited = await editResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["Cork", "Waterford"],
            edited.GetProperty("counties").EnumerateArray().Select(c => c.GetString()!).ToArray());

        // Deactivate retains record as inactive.
        using HttpResponseMessage deactResp = await Alice.PostAsJsonAsync($"{TerritoriesPath}/{territoryId}/deactivate", new { });
        Assert.Equal(HttpStatusCode.OK, deactResp.StatusCode);
        JsonElement deactivated = await deactResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(deactivated.GetProperty("isActive").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, deactivated.GetProperty("deactivatedAtUtc").ValueKind);

        JsonElement list = await Alice.GetFromJsonAsync<JsonElement>(TerritoriesPath);
        Assert.Single(list.GetProperty("territories").EnumerateArray());
    }

    [Fact]
    public async Task Should_AssignNonExclusively_Audit_Notify_BlockDeactivateWhileAssigned_AndExposeAcrossWholesalers()
    {
        HttpClient secondRep = await SignInAsync("rep2", "Rep Two");
        await GrantRoleAsync(secondRep, "Salesperson");

        Guid alphaId = await GetBusinessIdAsync(Alice, "Wholesaler");
        Guid betaId = await GetBusinessIdAsync(Bob, "Wholesaler");
        Guid carolId = await MemberIdAsync(Carol);
        Guid rep2Id = await MemberIdAsync(secondRep);

        // Create territories for Alpha and Beta.
        SwitchTo(Alice, "Wholesaler");
        using HttpResponseMessage t1Resp = await Alice.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "Alpha South",
            counties = new[] { "Cork", "Kerry" }
        });
        Guid t1Id = (await t1Resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using HttpResponseMessage t2Resp = await Alice.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "Alpha West",
            counties = new[] { "Clare" }
        });
        Guid t2Id = (await t2Resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        SwitchTo(Bob, "Wholesaler");
        using HttpResponseMessage tbResp = await Bob.PostAsJsonAsync(TerritoriesPath, new
        {
            name = "Beta North",
            counties = new[] { "Donegal" }
        });
        Guid tbId = (await tbResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Unaffiliated salesperson rejected.
        SwitchTo(Alice, "Wholesaler");
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"{TerritoriesPath}/{t1Id}/assignments", new { salespersonMemberId = carolId })));

        // Affiliate Carol with both Alpha and Beta, and rep2 with Alpha.
        await AffiliateAsync(Carol, Alice, alphaId);
        await AffiliateAsync(Carol, Bob, betaId);
        await AffiliateAsync(secondRep, Alice, alphaId);

        // Non-exclusive: assign Carol to t1, t2, and tb; assign rep2 to t1 as well.
        SwitchTo(Alice, "Wholesaler");
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"{TerritoriesPath}/{t1Id}/assignments", new { salespersonMemberId = carolId })));
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"{TerritoriesPath}/{t2Id}/assignments", new { salespersonMemberId = carolId })));
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"{TerritoriesPath}/{t1Id}/assignments", new { salespersonMemberId = rep2Id })));
        // Duplicate assignment rejected.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Alice.PostAsJsonAsync(
            $"{TerritoriesPath}/{t1Id}/assignments", new { salespersonMemberId = carolId })));

        SwitchTo(Bob, "Wholesaler");
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(Bob.PostAsJsonAsync(
            $"{TerritoriesPath}/{tbId}/assignments", new { salespersonMemberId = carolId })));

        // Salesperson sees assigned territories across all affiliated Wholesalers.
        SwitchTo(Carol, "Salesperson");
        JsonElement mine = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me/territories");
        Assert.Equal(3, mine.GetProperty("items").GetArrayLength());
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "TerritoryAssigned");

        // Editing territory notifies assigned salespeople.
        SwitchTo(Alice, "Wholesaler");
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Alice.PutAsJsonAsync($"{TerritoriesPath}/{t1Id}", new
        {
            name = "Alpha South Updated",
            counties = new[] { "Cork", "Waterford" }
        })));
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "TerritoryUpdated");
        Assert.Contains(await AlertsAsync(secondRep), a => Read(a).Item1 == "TerritoryUpdated");

        // Deactivation blocked while salespeople are assigned (409 Conflict).
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(
            Alice.PostAsJsonAsync($"{TerritoriesPath}/{t1Id}/deactivate", new { })));

        // Remove both assignments -> writes Unassigned audit + alerts -> deactivation succeeds.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.DeleteAsync($"{TerritoriesPath}/{t1Id}/assignments/{carolId}")));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.DeleteAsync($"{TerritoriesPath}/{t1Id}/assignments/{rep2Id}")));
        Assert.Contains(await AlertsAsync(Carol), a => Read(a).Item1 == "TerritoryUnassigned");

        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(
            Alice.PostAsJsonAsync($"{TerritoriesPath}/{t1Id}/deactivate", new { })));

        JsonElement view = await Alice.GetFromJsonAsync<JsonElement>(TerritoriesPath);
        Assert.True(view.GetProperty("auditTrail").GetArrayLength() >= 5);
        Assert.Contains(view.GetProperty("auditTrail").EnumerateArray(),
            e => e.GetProperty("action").GetString() == "Unassigned");
    }

    private async Task<Guid> MemberIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me")).GetProperty("memberId").GetGuid();

    private async Task<Guid> GetBusinessIdAsync(HttpClient client, string role)
    {
        SwitchTo(client, role);
        JsonElement me = await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me");
        return me.GetProperty("business").GetProperty("id").GetGuid();
    }

    private async Task AffiliateAsync(HttpClient salesperson, HttpClient wholesaler, Guid businessId)
    {
        Guid affiliationId = Guid.NewGuid();
        SwitchTo(salesperson, "Salesperson");
        using HttpResponseMessage req = await salesperson.PutAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}", new
        {
            businessId,
            note = "Territory rep"
        });
        req.EnsureSuccessStatusCode();
        SwitchTo(wholesaler, "Wholesaler");
        using HttpResponseMessage dec = await wholesaler.PostAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}/decision", new
        {
            accept = true
        });
        dec.EnsureSuccessStatusCode();
    }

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
}
