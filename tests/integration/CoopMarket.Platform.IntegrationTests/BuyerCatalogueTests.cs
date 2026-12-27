using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class BuyerCatalogueTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string Path = "/api/v1/catalogue/products";
    private readonly Guid _item = Guid.NewGuid(), _image = Guid.NewGuid(), _root = Guid.NewGuid();
    private Guid _business;

    private async Task PrepareAsync()
    {
        async Task RoleAsync(HttpClient client, string role)
        {
            using var response = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { role } });
            response.EnsureSuccessStatusCode();
        }
        await RoleAsync(Alice, "Wholesaler");
        await RoleAsync(Bob, "Retailer");
        await RoleAsync(Carol, "Customer");
        using var business = await Alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Market farm", contactEmail = "farm@example.ie", vatNumber = "IE1234567T",
            addressLine1 = "2 Main Street", place = "Cobh, Co. Cork"
        });
        business.EnsureSuccessStatusCode();
        _business = (await business.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await WithAsync<CatalogueDbContext, int>(db =>
        {
            var parent = new Category { Id = _root, Name = "Produce" };
            var child = new Category { Id = Guid.NewGuid(), ParentId = _root, Name = "Roots" };
            db.Categories.AddRange(parent, child);
            var delivery = new DeliverySettings { BusinessId = _business, Collection = true, Version = Guid.NewGuid() };
            delivery.Fees.Add(new DeliveryFee { County = "Cork", Amount = 0 });
            db.DeliverySettings.Add(delivery);
            Product Add(string name, Guid id, int quantity, ProductState state)
            {
                var product = new Product
                {
                    Id = id, BusinessId = _business, SellerRole = CommerceRole.Wholesaler, Category = child,
                    Name = name, Unit = "box", Sku = name, Description = "Grown outdoors", Highlights = "Hand picked",
                    Specifications = "Box of twelve", Brand = "Glen", Tags = "seasonal, irish",
                    MinimumOrderQuantity = 5, Available = quantity, UnitPrice = 10m, VatRate = 23m,
                    State = state, CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow()
                };
                product.Images.Add(new ProductImage { Id = id == _item ? _image : Guid.NewGuid(), Content = [1, 2, 3] });
                db.Products.Add(product);
                return product;
            }
            var carrots = Add("Carrots", _item, 25, ProductState.Active);
            carrots.Tiers.Add(new PriceTier { Quantity = 1, Price = 8, Role = CommerceRole.Retailer });
            carrots.Tiers.Add(new PriceTier { Quantity = 5, Price = 7, Role = CommerceRole.Retailer });
            Add("Parsnips", Guid.NewGuid(), 0, ProductState.Active);
            Add("Hidden", Guid.NewGuid(), 0, ProductState.Active).AutoHide = true;
            Add("Paused", Guid.NewGuid(), 20, ProductState.Paused);
            Add("Draft", Guid.NewGuid(), 20, ProductState.Draft);
            return db.SaveChangesAsync();
        });
    }

    private static async Task<JsonElement[]> SearchAsync(HttpClient buyer, string query = "") =>
        (await buyer.GetFromJsonAsync<JsonElement>($"{Path}?{query}")).GetProperty("products").EnumerateArray().ToArray();

    [Fact]
    public async Task Should_FilterDiscoverableProductsByRolePriceTextHierarchyAndDelivery()
    {
        using var noRole = await SignInAsync("dan", "Dan");
        Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync(Path)).StatusCode);
        await PrepareAsync();
        var customer = Assert.Single(await SearchAsync(Carol));
        Assert.Equal(12.30m, customer.GetProperty("unitPrice").GetDecimal());
        Assert.False(customer.TryGetProperty("tiers", out _));
        Assert.False(customer.TryGetProperty("contactEmail", out _));
        var all = await SearchAsync(Bob, "sort=price");
        Assert.Equal(2, all.Length);
        Assert.Equal(7m, all[0].GetProperty("unitPrice").GetDecimal());
        Assert.Equal("Out of stock", all[1].GetProperty("stockStatus").GetString());
        string filters = $"q=Glen%20outdoors%20seasonal%20Roots%20Carrots&category={_root}&min=7&max=7&seller=Wholesaler&moq=5&county=Cork&stock=available";
        Assert.Single(await SearchAsync(Bob, filters));
        Assert.Empty(await SearchAsync(Carol, filters));
        Assert.Empty(await SearchAsync(Bob, "q=Carrots&county=Antrim"));
        Assert.Empty(await SearchAsync(Bob, "q=Carrots&moq=4"));
        Assert.Empty(await SearchAsync(Bob, "rating=1"));
        Assert.Empty(await SearchAsync(Bob, "q=%25"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Bob.GetAsync($"{Path}?min=4&max=3")).StatusCode);
        string url = $"{Path}/{_item}/images/{_image}";
        Assert.Equal(HttpStatusCode.OK, (await Carol.GetAsync(url)).StatusCode);
        await WithAsync<CatalogueDbContext, int>(db => db.Products.Where(p => p.Id == _item)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.State, ProductState.Paused)));
        Assert.Empty(await SearchAsync(Carol));
        Assert.Equal(HttpStatusCode.NotFound, (await Carol.GetAsync(url)).StatusCode);
        await WithAsync<CommerceDbContext, int>(db => db.Businesses.Where(b => b.Id == _business)
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.IsComplete, false)));
        Assert.Empty(await SearchAsync(Bob));
    }
}
