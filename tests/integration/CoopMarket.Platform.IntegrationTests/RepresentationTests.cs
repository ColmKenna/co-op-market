using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Modules.Refusals;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Sam, a salesperson, manages products for Alice, a wholesaler, and never for anyone else.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class RepresentationTests(SqlServerFixture sqlServer) : MarketTests(sqlServer)
{
    private HttpClient Sam { get; set; } = null!;
    private Guid Affiliation { get; } = Guid.NewGuid();
    private string ForTheFarm => $"{CatalogueTests.Path}?business={Farm}";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Sam = await SignInAsync("sam", "Sam");
        await ChooseRolesAsync(Sam, "Salesperson");
        using HttpResponseMessage asked = await Sam.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{Affiliation}", new { businessId = Farm });
        asked.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Should_WorkOnTheProducts_OnlyWhileTheAffiliationIsActive()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync(ForTheFarm)));
        await AcceptAsync();

        JsonElement shown = await Sam.GetFromJsonAsync<JsonElement>(ForTheFarm);
        Assert.Equal("Market farm", shown.GetProperty("represents").GetString());
        Assert.Equal(2, shown.GetProperty("products").GetArrayLength());
        Guid created = await CreateAsync(Sam, "SAM-1");
        Assert.Equal((Farm, CommerceRole.Wholesaler), await WithAsync<CatalogueDbContext, (Guid, CommerceRole)>(async db =>
        {
            Product product = await db.Products.SingleAsync(found => found.Id == created);
            return (product.BusinessId, product.SellerRole);
        }));
        Assert.Equal(HttpStatusCode.OK, await EditAsync(Sam, Carrots));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Sam.GetAsync($"{CatalogueTests.Path}/{Carrots}/prices")));
        Assert.Equal(HttpStatusCode.NoContent, await ActAsync(Sam, Carrots, "pause"));
        Assert.Equal(HttpStatusCode.NoContent, await ActAsync(Sam, Carrots, "publish"));

        using HttpResponseMessage ended = await Alice.PostAsync($"/api/v1/commerce/affiliations/{Affiliation}/ending", null);
        ended.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync(ForTheFarm)));
        Assert.Equal(HttpStatusCode.Forbidden, await EditAsync(Sam, created));
        Assert.Equal(3, (await Alice.GetFromJsonAsync<JsonElement>(CatalogueTests.Path)).GetProperty("products").GetArrayLength());
    }

    [Fact]
    public async Task Should_KeepOutOfOtherCatalogues_And_RecordTheAttempt()
    {
        await AcceptAsync();
        await ChooseRolesAsync(Bob, "Wholesaler", "Retailer", "Customer");
        Guid other = await OpenBusinessAsync(Bob, "Hill farm");
        int before = await RefusalsAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync(CatalogueTests.Path)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync($"{CatalogueTests.Path}?business={other}")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(
            Sam.PostAsJsonAsync($"{CatalogueTests.Path}?business={other}", CatalogueTests.Draft("X"))));
        Assert.Equal(HttpStatusCode.Forbidden, await EditAsync(Sam, Bread));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync($"{CatalogueTests.Path}/{Bread}/changes")));
        // Not even a seller can name another business.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.GetAsync($"{CatalogueTests.Path}?business={other}")));
        Assert.Equal(before + 6, await RefusalsAsync());

        // Deleting products for good, and how the wholesaler delivers, stay with the wholesaler.
        Assert.Equal(HttpStatusCode.Forbidden, await ActAsync(Sam, Carrots, "delete"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync("/api/v1/catalogue/me/delivery")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Sam.GetAsync("/api/v1/catalogue/me/low-stock")));
        Assert.Equal(HttpStatusCode.NoContent, await ActAsync(Alice, Carrots, "delete"));
    }

    [Fact]
    public async Task Should_SayWhoChangedAProduct_And_ForgetThemWhenTheyLeave()
    {
        await AcceptAsync();
        Guid created = await CreateAsync(Sam, "SAM-1");
        Assert.Equal(HttpStatusCode.OK, await EditAsync(Alice, created));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Sam.PutAsJsonAsync($"{CatalogueTests.Path}/{created}/inventory", new
        {
            version = await VersionAsync(created), available = 40, lowStockThreshold = 10, autoHide = false
        })));
        Assert.Equal(["StockChanged Sam", "DetailsChanged Ally", "Created Sam"], await ChangesAsync(created));

        Assert.Equal(["StockChanged Sam", "DetailsChanged Market farm", "Created Sam"], await ChangesAsync(created, Sam));

        for (int i = 0; i < 25; i++)
            Assert.Equal(HttpStatusCode.OK, await EditAsync(Alice, created));
        string[] changes = await ChangesAsync(created);
        Assert.Equal((20, "Created Sam"), (changes.Length, changes[^1]));

        // Stock that runs out is news for the wholesaler, whoever changed it.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Sam.PutAsJsonAsync($"{CatalogueTests.Path}/{created}/inventory", new
        {
            version = await VersionAsync(created), available = 3, lowStockThreshold = 10, autoHide = false
        })));
        Assert.Contains(await AlertsAsync(Alice), alert => alert.GetProperty("kind").GetString() == "LowStock");
        Assert.DoesNotContain(await AlertsAsync(Sam), alert => alert.GetProperty("kind").GetString() == "LowStock");

        Guid sam = await MemberIdAsync(Sam);
        await WithAsync<ICatalogueDirectory, int>(async catalogue =>
        {
            await catalogue.EraseAsync(sam, CancellationToken.None);
            return 0;
        });
        Assert.Equal("Created ", (await ChangesAsync(created))[^1]);
        Assert.Equal(0, await WithAsync<CatalogueDbContext, int>(db => db.ProductChanges.CountAsync(change => change.MemberId == sam)));
    }

    private async Task AcceptAsync()
    {
        using HttpResponseMessage response = await Alice.PostAsJsonAsync(
            $"/api/v1/commerce/affiliations/{Affiliation}/decision", new { accept = true });
        response.EnsureSuccessStatusCode();
    }

    private async Task<Guid> CreateAsync(HttpClient client, string sku)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(ForTheFarm, CatalogueTests.Draft(sku));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<string> VersionAsync(Guid product) => WithAsync<CatalogueDbContext, string>(async db =>
        Convert.ToBase64String(await db.Products.Where(found => found.Id == product).Select(found => found.Version).SingleAsync()));

    private async Task<HttpStatusCode> EditAsync(HttpClient client, Guid product) => await StatusOfAsync(client.PutAsJsonAsync(
        $"{CatalogueTests.Path}/{product}", CatalogueTests.Draft($"{product:N}") with { Version = await VersionAsync(product) }));

    private async Task<HttpStatusCode> ActAsync(HttpClient client, Guid product, string action) => await StatusOfAsync(client.PostAsJsonAsync(
        $"{CatalogueTests.Path}/{product}/actions", new { version = await VersionAsync(product), action, confirm = true }));

    private async Task<string[]> ChangesAsync(Guid product, HttpClient? client = null) =>
    [
        .. (await (client ?? Alice).GetFromJsonAsync<JsonElement[]>($"{CatalogueTests.Path}/{product}/changes"))!
            .Select(change => $"{change.GetProperty("kind").GetString()} {change.GetProperty("by").GetString()}")
    ];

    private Task<int> RefusalsAsync() => WithAsync<RefusalsDbContext, int>(db => db.RefusedRequests.CountAsync());
}
