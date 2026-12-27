using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice and Carol sell. Bob buys, as a retailer and as a private customer.</summary>
public abstract class MarketTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    protected const string Path = "/api/v1/cart";
    protected Guid Carrots { get; } = Guid.NewGuid();
    protected Guid Parsnips { get; } = Guid.NewGuid();
    protected Guid Bread { get; } = Guid.NewGuid();
    protected Guid Farm { get; private set; }
    protected Guid Bakery { get; private set; }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await ChooseRolesAsync(Alice, "Wholesaler", "Customer");
        await ChooseRolesAsync(Bob, "Retailer", "Customer");
        await ChooseRolesAsync(Carol, "Retailer");
        Farm = await OpenBusinessAsync(Alice, "Market farm");
        Bakery = await OpenBusinessAsync(Carol, "Village bakery");
        await WithAsync<CatalogueDbContext, int>(db =>
        {
            var category = new Category { Id = Guid.NewGuid(), Name = "Food" };
            Product carrots = Create(Carrots, Farm, CommerceRole.Wholesaler, "Carrots", minimum: 5, available: 25);
            carrots.Tiers.Add(new PriceTier { Quantity = 1, Price = 8, Role = CommerceRole.Retailer });
            carrots.Tiers.Add(new PriceTier { Quantity = 10, Price = 7, Role = CommerceRole.Retailer });
            db.Products.AddRange(
                carrots,
                Create(Parsnips, Farm, CommerceRole.Wholesaler, "Parsnips", minimum: 1, available: 40),
                Create(Bread, Bakery, CommerceRole.Retailer, "Bread", minimum: 1, available: 3));
            return db.SaveChangesAsync();

            Product Create(Guid id, Guid business, CommerceRole seller, string name, int minimum, int available)
            {
                var product = new Product
                {
                    Id = id, BusinessId = business, SellerRole = seller, Category = category, Name = name, Unit = "box",
                    Sku = name, Description = name, MinimumOrderQuantity = minimum, Available = available,
                    UnitPrice = 10m, VatRate = 23m, State = ProductState.Active, CreatedAtUtc = Clock.GetUtcNow(),
                    PublishedAtUtc = Clock.GetUtcNow()
                };
                product.Images.Add(new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] });
                return product;
            }
        });
    }

    protected static async Task ChooseRolesAsync(HttpClient client, params string[] roles)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles, defaultRole = roles[0] });
        response.EnsureSuccessStatusCode();
    }

    protected static async Task<Guid> OpenBusinessAsync(HttpClient client, string name, string? phone = "021 555 0100")
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name, contactEmail = "trade@example.ie", vatNumber = "IE1234567T", addressLine1 = "2 Main Street",
            place = "Cobh, Co. Cork", phone
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    protected static void SwitchTo(HttpClient client, string role)
    {
        client.DefaultRequestHeaders.Remove("X-Active-Role");
        client.DefaultRequestHeaders.Add("X-Active-Role", role);
    }

    private protected Task<int> ChangeProductAsync(Guid id, Action<Product> change) =>
        WithAsync<CatalogueDbContext, int>(async db =>
        {
            change(await db.Products.SingleAsync(product => product.Id == id));
            return await db.SaveChangesAsync();
        });

    protected static async Task<Guid> MemberIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me")).GetProperty("memberId").GetGuid();

    protected static Task<JsonElement> CartAsync(HttpClient client) => client.GetFromJsonAsync<JsonElement>(Path);

    protected static async Task<int> CountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>($"{Path}/count")).GetProperty("count").GetInt32();

    protected static JsonElement Line(JsonElement cart, Guid product) =>
        cart.GetProperty("sellers").EnumerateArray().SelectMany(seller => seller.GetProperty("lines").EnumerateArray())
            .Single(line => line.GetProperty("productId").GetGuid() == product);

    protected static Task<string?> AddAsync(HttpClient client, Guid product, int quantity) =>
        ErrorAsync(client.PostAsJsonAsync($"{Path}/products/{product}", new { quantity }));

    protected static Task<string?> SetAsync(HttpClient client, Guid product, int quantity) =>
        ErrorAsync(client.PutAsJsonAsync($"{Path}/products/{product}", new { quantity }));

    protected static Task<HttpStatusCode> RemoveAsync(HttpClient client, Guid product) =>
        StatusOfAsync(client.DeleteAsync($"{Path}/products/{product}"));

    protected static async Task<string?> ErrorAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("quantity")[0].GetString();
    }
}
