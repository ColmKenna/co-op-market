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
