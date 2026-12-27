using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class CatalogueTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    internal const string Path = "/api/v1/catalogue/me/products";

    internal static DraftRequest Draft(string sku) =>
        new("Carrots", sku, "Fresh carrots", "box", 5, null, "Vegetables", false);

    [Fact]
    public async Task Should_KeepDraftsPrivate_BeforeAndAfterProfileCompletion()
    {
        await ChooseAsync(Alice, "Wholesaler");
        await ChooseAsync(Bob, "Retailer");
        await ChooseAsync(Carol, "Customer");
        using var created = await Alice.PostAsJsonAsync(Path, Draft(" BOX-1 ") with { PublishOnCompletion = true });
        created.EnsureSuccessStatusCode();
        var catalogue = await Alice.GetFromJsonAsync<JsonElement>(Path);
        Assert.False(catalogue.GetProperty("complete").GetBoolean());
        var product = Assert.Single(catalogue.GetProperty("products").EnumerateArray());
        Assert.Equal("BOX-1", product.GetProperty("sku").GetString());
        Assert.Equal("Draft", product.GetProperty("state").GetString());
        Assert.True(product.GetProperty("publishOnCompletion").GetBoolean());
        Assert.Empty((await Bob.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await Carol.GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Carol.PostAsJsonAsync(Path, Draft("C"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PostAsJsonAsync(Path, Draft("box-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bob.PostAsJsonAsync(Path, Draft("BOX-1"))).StatusCode);

        Guid parent = product.GetProperty("categoryId").GetGuid();
        using var child = await Alice.PostAsJsonAsync(Path, Draft("BOX-2") with { CategoryId = parent, NewCategory = "Roots" });
        child.EnsureSuccessStatusCode();
        using var profile = await Alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Farm", contactEmail = "farm@example.ie", isNotVatRegistered = true,
            addressLine1 = "2 Main Street", place = "Cobh, Co. Cork"
        });
        profile.EnsureSuccessStatusCode();
        var after = await Alice.GetFromJsonAsync<JsonElement>(Path);
        Assert.True(after.GetProperty("complete").GetBoolean());
        var products = after.GetProperty("products").EnumerateArray().ToArray();
        Assert.Equal(2, products.Length);
        Assert.All(products, p => Assert.Equal("Draft", p.GetProperty("state").GetString())); // Neither has a photo.
        Assert.Contains(products, p => !p.GetProperty("publishOnCompletion").GetBoolean());
        Assert.Contains(after.GetProperty("categories").EnumerateArray(),
            c => c.GetProperty("path").GetString() == "Vegetables / Roots");
    }

    [Fact]
    public async Task Should_RequireValidProductDetailsAndScopeEditingToSellerRole()
    {
        await ChooseAsync(Alice, "Retailer", "Wholesaler", "Salesperson");
        using var invalid = await Alice.PostAsJsonAsync(Path, Draft("") with
        {
            Name = " ", Description = null, Unit = "", MinimumOrderQuantity = 0, CategoryId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var errors = (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (string field in new[] { "name", "sku", "unit", "description", "minimumOrderQuantity", "categoryId" })
            Assert.True(errors.TryGetProperty(field, out _), field);
        using var saved = await Alice.PostAsJsonAsync(Path, Draft("STOCK1"));
        saved.EnsureSuccessStatusCode();
        Alice.DefaultRequestHeaders.Add("X-Active-Role", "Wholesaler");
        Assert.Empty((await Alice.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PostAsJsonAsync(Path, Draft("stock1"))).StatusCode);
        Alice.DefaultRequestHeaders.Remove("X-Active-Role");
        Alice.DefaultRequestHeaders.Add("X-Active-Role", "Salesperson");
        Assert.Equal(HttpStatusCode.Forbidden, (await Alice.GetAsync(Path)).StatusCode);
    }

    private static async Task ChooseAsync(HttpClient client, params string[] roles)
    {
        using var response = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles, defaultRole = roles[0] });
        response.EnsureSuccessStatusCode();
    }
}
