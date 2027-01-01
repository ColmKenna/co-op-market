using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers US-117 Salesperson 7-stage opportunity pipeline against SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PipelineTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string PipelinePath = "/api/v1/pipeline";
    private Guid _wholesalerId;
    private Guid _retailerId;
    private Guid _productId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await GrantRoleAsync(Alice, "Wholesaler");
        await GrantRoleAsync(Bob, "Retailer");
        await GrantRoleAsync(Carol, "Salesperson");
        await GrantRoleAsync(Bob, "Wholesaler");

        _wholesalerId = await SaveCompleteBusinessAsync(Alice, "Emerald Growers", "Wholesaler", "Cobh, Co. Cork", "IE1234567T");
        _retailerId = await SaveCompleteBusinessAsync(Bob, "Cobh Corner Shop", "Retailer", "Cobh, Co. Cork", "IE1234567WA");
        _productId = await SeedActiveProductAsync(_wholesalerId, "Organic Apples", "PIP-APP-1", 10m);

        await AffiliateAsync(Carol, Alice, _wholesalerId);
    }

    [Fact]
    public async Task Should_SupportManualProspect_AutoAdvance_GoneCold_AndMandatoryClosedLostReason()
    {
        SwitchTo(Carol, "Salesperson");

        // Manual creation starts at Prospecting.
        using HttpResponseMessage createdResp = await Carol.PostAsJsonAsync(PipelinePath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId
        });
        Assert.Equal(HttpStatusCode.Created, createdResp.StatusCode);
        JsonElement created = await createdResp.Content.ReadFromJsonAsync<JsonElement>();
        Guid oppId = created.GetProperty("id").GetGuid();
        Assert.Equal("Prospecting", created.GetProperty("stage").GetString());
        Assert.False(created.GetProperty("isGoneCold").GetBoolean());

        // Duplicate create returns 409 Conflict.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Carol.PostAsJsonAsync(PipelinePath, new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId
        })));

        // Product outreach auto-advances Prospecting -> Contacted.
        using HttpResponseMessage outreach = await Carol.PostAsJsonAsync("/api/v1/meetings/outreach", new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            productId = _productId,
            note = "Opening outreach"
        });
        outreach.EnsureSuccessStatusCode();

        // Meeting request auto-advances Contacted -> MeetingScheduled.
        using HttpResponseMessage meeting = await Carol.PostAsJsonAsync("/api/v1/meetings", new
        {
            wholesalerBusinessId = _wholesalerId,
            retailerBusinessId = _retailerId,
            proposedStartUtc = Clock.GetUtcNow().AddDays(2),
            durationMinutes = 30,
            locationType = "InPerson",
            agenda = "Pipeline walkthrough",
            productIds = new[] { _productId }
        });
        meeting.EnsureSuccessStatusCode();

        // Advance clock by 31 days -> flagged Gone Cold, never auto-closed.
        Clock.Advance(TimeSpan.FromDays(31));
        JsonElement board = await Carol.GetFromJsonAsync<JsonElement>(PipelinePath);
        JsonElement oppCard = Assert.Single(board.GetProperty("items").EnumerateArray());
        Assert.Equal("MeetingScheduled", oppCard.GetProperty("stage").GetString());
        Assert.True(oppCard.GetProperty("isGoneCold").GetBoolean());
        Assert.Equal("Emerald Growers", oppCard.GetProperty("wholesalerName").GetString());

        // ClosedLost requires a reason.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Carol.PutAsJsonAsync($"{PipelinePath}/{oppId}/stage", new
        {
            stage = "ClosedLost",
            closedLostReason = "   "
        })));

        // Move to ClosedLost with mandatory reason -> clears Gone Cold and stores reason.
        using HttpResponseMessage closedResp = await Carol.PutAsJsonAsync($"{PipelinePath}/{oppId}/stage", new
        {
            stage = "ClosedLost",
            closedLostReason = "Retailer selected another seasonal supplier"
        });
        Assert.Equal(HttpStatusCode.OK, closedResp.StatusCode);
        JsonElement closed = await closedResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ClosedLost", closed.GetProperty("stage").GetString());
        Assert.False(closed.GetProperty("isGoneCold").GetBoolean());
        Assert.Equal("Retailer selected another seasonal supplier", closed.GetProperty("closedLostReason").GetString());

        // Detail view returns full transition history, meetings, and products discussed.
        JsonElement detail = await Carol.GetFromJsonAsync<JsonElement>($"{PipelinePath}/{oppId}");
        Assert.True(detail.GetProperty("transitions").GetArrayLength() >= 4);
        Assert.Single(detail.GetProperty("meetings").EnumerateArray());
        Assert.Contains(detail.GetProperty("productsDiscussed").EnumerateArray(),
            e => e.GetString() == "Organic Apples");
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
            note = "Pipeline rep"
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
