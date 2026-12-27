using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Alice and Carol sell. Bob buys, as a retailer and as a private customer.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class CartTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    private const string Path = "/api/v1/cart";
    private readonly Guid _carrots = Guid.NewGuid(), _parsnips = Guid.NewGuid(), _bread = Guid.NewGuid();
    private Guid _farm, _bakery;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await ChooseRolesAsync(Alice, "Wholesaler", "Customer");
        await ChooseRolesAsync(Bob, "Retailer", "Customer");
        await ChooseRolesAsync(Carol, "Retailer");
        _farm = await OpenBusinessAsync(Alice, "Market farm");
        _bakery = await OpenBusinessAsync(Carol, "Village bakery");
        await WithAsync<CatalogueDbContext, int>(db =>
        {
            var category = new Category { Id = Guid.NewGuid(), Name = "Food" };
            Product carrots = Create(_carrots, _farm, CommerceRole.Wholesaler, "Carrots", minimum: 5, available: 25);
            carrots.Tiers.Add(new PriceTier { Quantity = 1, Price = 8, Role = CommerceRole.Retailer });
            carrots.Tiers.Add(new PriceTier { Quantity = 10, Price = 7, Role = CommerceRole.Retailer });
            db.Products.AddRange(
                carrots,
                Create(_parsnips, _farm, CommerceRole.Wholesaler, "Parsnips", minimum: 1, available: 40),
                Create(_bread, _bakery, CommerceRole.Retailer, "Bread", minimum: 1, available: 3));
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

    [Fact]
    public async Task Should_GroupBySellerAndUsePricesForTheQuantity()
    {
        Assert.Empty((await CartAsync(Bob)).GetProperty("sellers").EnumerateArray());
        Assert.Null(await AddAsync(Bob, _carrots, 5));
        Assert.Null(await AddAsync(Bob, _bread, 2));
        Assert.Null(await AddAsync(Bob, _parsnips, 1));

        JsonElement cart = await CartAsync(Bob);
        JsonElement[] sellers = [.. cart.GetProperty("sellers").EnumerateArray()];
        Assert.Equal(["Market farm", "Village bakery"], sellers.Select(seller => seller.GetProperty("name").GetString()));
        Assert.Equal([50m, 20m], sellers.Select(seller => seller.GetProperty("subtotal").GetDecimal()));
        Assert.Equal(70m, cart.GetProperty("total").GetDecimal());
        Assert.Equal(3, await CountAsync(Bob));
        JsonElement carrots = Line(cart, _carrots);
        Assert.Equal(8m, carrots.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(40m, carrots.GetProperty("total").GetDecimal());
        Assert.Equal("Excludes VAT", carrots.GetProperty("vatLabel").GetString());
        Assert.Equal(JsonValueKind.Null, carrots.GetProperty("problem").ValueKind);

        // The same product again adds to the line, and reaches the volume price.
        Assert.Null(await AddAsync(Bob, _carrots, 5));
        carrots = Line(await CartAsync(Bob), _carrots);
        Assert.Equal(10, carrots.GetProperty("quantity").GetInt32());
        Assert.Equal(7m, carrots.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(JsonValueKind.Null, carrots.GetProperty("priceSeen").ValueKind);
        Assert.Null(await SetAsync(Bob, _carrots, 9));
        Assert.Equal(72m, Line(await CartAsync(Bob), _carrots).GetProperty("total").GetDecimal());

        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, _carrots));
        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, _carrots));
        Assert.Equal(30m, (await CartAsync(Bob)).GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Should_KeepACartForEachRoleAndMember()
    {
        Assert.Null(await AddAsync(Bob, _carrots, 5));
        SwitchTo(Bob, "Customer");
        Assert.Equal(0, await CountAsync(Bob));
        Assert.Null(await AddAsync(Bob, _carrots, 6));
        JsonElement line = Line(await CartAsync(Bob), _carrots);
        Assert.Equal(6, line.GetProperty("quantity").GetInt32());
        Assert.Equal(12.30m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal("Includes VAT", line.GetProperty("vatLabel").GetString());

        SwitchTo(Bob, "Retailer");
        Assert.Equal(5, Line(await CartAsync(Bob), _carrots).GetProperty("quantity").GetInt32());
        Assert.Equal(0, await CountAsync(Carol));
        using HttpClient noRole = await SignInAsync("dan", "Dan");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(noRole.GetAsync(Path)));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(OpenVisitor().GetAsync(Path)));
    }

    [Fact]
    public async Task Should_RefuseWhatCannotBeBought()
    {
        Assert.Contains("minimum order is 5", await AddAsync(Bob, _carrots, 4));
        Assert.Contains("at least 1", await AddAsync(Bob, _bread, 0));
        Assert.Contains("Only 3 left", await AddAsync(Bob, _bread, 4));
        Assert.Contains("isn't for sale", await AddAsync(Bob, Guid.NewGuid(), 5));
        Assert.Contains("your own product", await AddAsync(Alice, _carrots, 5));
        SwitchTo(Alice, "Customer");
        Assert.Contains("your own product", await AddAsync(Alice, _carrots, 5));
        Assert.Contains("isn't in your cart", await SetAsync(Bob, _bread, 1));

        Assert.Null(await AddAsync(Bob, _bread, 2));
        Assert.Contains("you already have 2", await AddAsync(Bob, _bread, 2));
        Assert.Contains("you already have 2", await AddAsync(Bob, _bread, int.MaxValue));
        Assert.Contains("Only 3 left", await SetAsync(Bob, _bread, 4));
        Assert.Contains("at least 1", await SetAsync(Bob, _bread, -1));
        Assert.Equal(2, Line(await CartAsync(Bob), _bread).GetProperty("quantity").GetInt32());

        await ChangeProductAsync(_carrots, product => product.Available = 0);
        Assert.Contains("out of stock", await AddAsync(Bob, _carrots, 5));
        Assert.Equal(1, await CountAsync(Bob));

        JsonElement own = await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/catalogue/products/{_carrots}");
        Assert.True(own.GetProperty("isYours").GetBoolean());
        JsonElement theirs = await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/catalogue/products/{_carrots}");
        Assert.False(theirs.GetProperty("isYours").GetBoolean());
    }

    [Fact]
    public async Task Should_MarkEveryLineThatChanged_And_CountOnlyWhatCanBeBought()
    {
        Assert.Null(await AddAsync(Bob, _carrots, 5));
        Assert.Null(await AddAsync(Bob, _parsnips, 2));
        Assert.Null(await AddAsync(Bob, _bread, 3));

        await ChangeProductAsync(_parsnips, product => product.UnitPrice = 12m);
        await ChangeProductAsync(_bread, product => product.Available = 1);
        await ChangeProductAsync(_carrots, product => product.MinimumOrderQuantity = 6);
        JsonElement cart = await CartAsync(Bob);
        Assert.Equal(10m, Line(cart, _parsnips).GetProperty("priceSeen").GetDecimal());
        Assert.Equal(24m, Line(cart, _parsnips).GetProperty("total").GetDecimal());
        Assert.Equal("ShortStock", Line(cart, _bread).GetProperty("problem").GetString());
        Assert.Equal(1, Line(cart, _bread).GetProperty("left").GetInt32());
        Assert.Equal("BelowMinimum", Line(cart, _carrots).GetProperty("problem").GetString());
        Assert.Equal(94m, cart.GetProperty("total").GetDecimal());

        // The marker stays while other lines change, until the buyer sets this quantity again.
        Assert.Null(await SetAsync(Bob, _bread, 1));
        Assert.Equal(10m, Line(await CartAsync(Bob), _parsnips).GetProperty("priceSeen").GetDecimal());
        Assert.Null(await SetAsync(Bob, _parsnips, 2));
        Assert.Equal(JsonValueKind.Null, Line(await CartAsync(Bob), _parsnips).GetProperty("priceSeen").ValueKind);

        await ChangeProductAsync(_bread, product => product.Available = 0);
        await ChangeProductAsync(_carrots, product => product.State = ProductState.Paused);
        cart = await CartAsync(Bob);
        Assert.Equal("SoldOut", Line(cart, _bread).GetProperty("problem").GetString());
        Assert.Equal("Withdrawn", Line(cart, _carrots).GetProperty("problem").GetString());
        Assert.Equal("Carrots", Line(cart, _carrots).GetProperty("name").GetString());
        Assert.Equal(24m, cart.GetProperty("total").GetDecimal());
        Assert.Contains("isn't for sale", await SetAsync(Bob, _carrots, 6));

        await WithAsync<CommerceDbContext, int>(db => db.Businesses.Where(business => business.Id == _farm)
            .ExecuteUpdateAsync(set => set.SetProperty(business => business.IsHidden, true)));
        cart = await CartAsync(Bob);
        Assert.Equal(JsonValueKind.Null, cart.GetProperty("sellers")[0].GetProperty("name").ValueKind);
        Assert.Equal(0m, cart.GetProperty("total").GetDecimal());
        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, _carrots));
    }

    [Fact]
    public async Task Should_LoseNothing_When_TwoTabsChangeTheSameCart()
    {
        string?[] errors = await Task.WhenAll(AddAsync(Bob, _carrots, 5), AddAsync(Bob, _parsnips, 1));
        Assert.All(errors, Assert.Null);
        Assert.Equal(2, await CountAsync(Bob));
        errors = await Task.WhenAll(AddAsync(Bob, _parsnips, 1), AddAsync(Bob, _parsnips, 1));
        Assert.All(errors, Assert.Null);
        Assert.Equal(3, Line(await CartAsync(Bob), _parsnips).GetProperty("quantity").GetInt32());
    }

    [Fact]
    public async Task Should_LimitHowManyProductsFitInACart()
    {
        Assert.Null(await AddAsync(Bob, _bread, 1));
        await WithAsync<OrderingDbContext, int>(async db =>
        {
            Cart cart = await db.Carts.SingleAsync();
            for (int i = 1; i < Cart.LineLimit; i++)
                db.CartLines.Add(new CartLine
                {
                    CartId = cart.Id, ProductId = Guid.NewGuid(), BusinessId = _farm, Name = "Old", Unit = "box", Quantity = 1
                });
            return await db.SaveChangesAsync();
        });
        Assert.Contains("already has 100 products", await AddAsync(Bob, _parsnips, 1));
        Assert.Null(await AddAsync(Bob, _bread, 1));
    }

    [Fact]
    public async Task Should_ExportAndEraseCarts_And_TakeALeavingSellersProductsOutOfOthers()
    {
        Assert.Null(await AddAsync(Bob, _carrots, 5));
        Assert.Null(await AddAsync(Bob, _bread, 2));
        SwitchTo(Alice, "Customer");
        Assert.Null(await AddAsync(Alice, _bread, 1));
        Guid bob = await MemberIdAsync(Bob), alice = await MemberIdAsync(Alice);

        await using (AsyncServiceScope scope = Services.CreateAsyncScope())
        {
            OrderingData data = scope.ServiceProvider.GetServices<IMemberDataSource>().OfType<OrderingData>().Single();
            PendingExportSections pending = await data.CollectAsync(new ExportedMember(bob, "bob"), CancellationToken.None);
            ExportSection section = Assert.Single(pending.Build(new ExportedNames(bob, new Dictionary<Guid, string>())));
            string json = JsonSerializer.Serialize(section.Content);
            Assert.Contains("Retailer", json);
            Assert.Contains("Carrots", json);
            Assert.Contains("Bread", json);
        }

        await WithAsync<IOrderingDirectory, int>(async ordering =>
        {
            await ordering.EraseAsync(alice, CancellationToken.None);
            return 0;
        });
        Assert.Equal(0, await CountAsync(Alice));
        Assert.Equal(20m, (await CartAsync(Bob)).GetProperty("total").GetDecimal());
        Assert.Equal(1, await CountAsync(Bob));
    }

    private static async Task ChooseRolesAsync(HttpClient client, params string[] roles)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles, defaultRole = roles[0] });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> OpenBusinessAsync(HttpClient client, string name)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name, contactEmail = "trade@example.ie", vatNumber = "IE1234567T", addressLine1 = "2 Main Street",
            place = "Cobh, Co. Cork"
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static void SwitchTo(HttpClient client, string role)
    {
        client.DefaultRequestHeaders.Remove("X-Active-Role");
        client.DefaultRequestHeaders.Add("X-Active-Role", role);
    }

    private Task<int> ChangeProductAsync(Guid id, Action<Product> change) =>
        WithAsync<CatalogueDbContext, int>(async db =>
        {
            change(await db.Products.SingleAsync(product => product.Id == id));
            return await db.SaveChangesAsync();
        });

    private static async Task<Guid> MemberIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me")).GetProperty("memberId").GetGuid();

    private static Task<JsonElement> CartAsync(HttpClient client) => client.GetFromJsonAsync<JsonElement>(Path);

    private static async Task<int> CountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>($"{Path}/count")).GetProperty("count").GetInt32();

    private static JsonElement Line(JsonElement cart, Guid product) =>
        cart.GetProperty("sellers").EnumerateArray().SelectMany(seller => seller.GetProperty("lines").EnumerateArray())
            .Single(line => line.GetProperty("productId").GetGuid() == product);

    private static Task<string?> AddAsync(HttpClient client, Guid product, int quantity) =>
        ErrorAsync(client.PostAsJsonAsync($"{Path}/products/{product}", new { quantity }));

    private static Task<string?> SetAsync(HttpClient client, Guid product, int quantity) =>
        ErrorAsync(client.PutAsJsonAsync($"{Path}/products/{product}", new { quantity }));

    private static Task<HttpStatusCode> RemoveAsync(HttpClient client, Guid product) =>
        StatusOfAsync(client.DeleteAsync($"{Path}/products/{product}"));

    private static async Task<string?> ErrorAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").GetProperty("quantity")[0].GetString();
    }
}
