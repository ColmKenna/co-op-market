using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class CartTests(SqlServerFixture sqlServer) : MarketTests(sqlServer)
{
    [Fact]
    public async Task Should_GroupBySellerAndUsePricesForTheQuantity()
    {
        Assert.Empty((await CartAsync(Bob)).GetProperty("sellers").EnumerateArray());
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Null(await AddAsync(Bob, Bread, 2));
        Assert.Null(await AddAsync(Bob, Parsnips, 1));

        JsonElement cart = await CartAsync(Bob);
        JsonElement[] sellers = [.. cart.GetProperty("sellers").EnumerateArray()];
        Assert.Equal(["Market farm", "Village bakery"], sellers.Select(seller => seller.GetProperty("name").GetString()));
        Assert.Equal([50m, 20m], sellers.Select(seller => seller.GetProperty("subtotal").GetDecimal()));
        Assert.Equal(70m, cart.GetProperty("total").GetDecimal());
        Assert.Equal(3, await CountAsync(Bob));
        JsonElement carrots = Line(cart, Carrots);
        Assert.Equal(8m, carrots.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(40m, carrots.GetProperty("total").GetDecimal());
        Assert.Equal("Excludes VAT", carrots.GetProperty("vatLabel").GetString());
        Assert.Equal(JsonValueKind.Null, carrots.GetProperty("problem").ValueKind);

        // The same product again adds to the line, and reaches the volume price.
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        carrots = Line(await CartAsync(Bob), Carrots);
        Assert.Equal(10, carrots.GetProperty("quantity").GetInt32());
        Assert.Equal(7m, carrots.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(JsonValueKind.Null, carrots.GetProperty("priceSeen").ValueKind);
        Assert.Null(await SetAsync(Bob, Carrots, 9));
        Assert.Equal(72m, Line(await CartAsync(Bob), Carrots).GetProperty("total").GetDecimal());

        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, Carrots));
        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, Carrots));
        Assert.Equal(30m, (await CartAsync(Bob)).GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Should_KeepACartForEachRoleAndMember()
    {
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        SwitchTo(Bob, "Customer");
        Assert.Equal(0, await CountAsync(Bob));
        Assert.Null(await AddAsync(Bob, Carrots, 6));
        JsonElement line = Line(await CartAsync(Bob), Carrots);
        Assert.Equal(6, line.GetProperty("quantity").GetInt32());
        Assert.Equal(12.30m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal("Includes VAT", line.GetProperty("vatLabel").GetString());

        SwitchTo(Bob, "Retailer");
        Assert.Equal(5, Line(await CartAsync(Bob), Carrots).GetProperty("quantity").GetInt32());
        Assert.Equal(0, await CountAsync(Carol));
        using HttpClient noRole = await SignInAsync("dan", "Dan");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(noRole.GetAsync(Path)));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(OpenVisitor().GetAsync(Path)));
    }

    [Fact]
    public async Task Should_RefuseWhatCannotBeBought()
    {
        Assert.Contains("minimum order is 5", await AddAsync(Bob, Carrots, 4));
        Assert.Contains("at least 1", await AddAsync(Bob, Bread, 0));
        Assert.Contains("Only 3 left", await AddAsync(Bob, Bread, 4));
        Assert.Contains("isn't for sale", await AddAsync(Bob, Guid.NewGuid(), 5));
        Assert.Contains("your own product", await AddAsync(Alice, Carrots, 5));
        SwitchTo(Alice, "Customer");
        Assert.Contains("your own product", await AddAsync(Alice, Carrots, 5));
        Assert.Contains("isn't in your cart", await SetAsync(Bob, Bread, 1));

        Assert.Null(await AddAsync(Bob, Bread, 2));
        Assert.Contains("you already have 2", await AddAsync(Bob, Bread, 2));
        Assert.Contains("you already have 2", await AddAsync(Bob, Bread, int.MaxValue));
        Assert.Contains("Only 3 left", await SetAsync(Bob, Bread, 4));
        Assert.Contains("at least 1", await SetAsync(Bob, Bread, -1));
        Assert.Equal(2, Line(await CartAsync(Bob), Bread).GetProperty("quantity").GetInt32());

        await ChangeProductAsync(Carrots, product => product.Available = 0);
        Assert.Contains("out of stock", await AddAsync(Bob, Carrots, 5));
        Assert.Equal(1, await CountAsync(Bob));

        JsonElement own = await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/catalogue/products/{Carrots}");
        Assert.True(own.GetProperty("isYours").GetBoolean());
        JsonElement theirs = await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/catalogue/products/{Carrots}");
        Assert.False(theirs.GetProperty("isYours").GetBoolean());
    }

    [Fact]
    public async Task Should_MarkEveryLineThatChanged_And_CountOnlyWhatCanBeBought()
    {
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Null(await AddAsync(Bob, Parsnips, 2));
        Assert.Null(await AddAsync(Bob, Bread, 3));

        await ChangeProductAsync(Parsnips, product => product.UnitPrice = 12m);
        await ChangeProductAsync(Bread, product => product.Available = 1);
        await ChangeProductAsync(Carrots, product => product.MinimumOrderQuantity = 6);
        JsonElement cart = await CartAsync(Bob);
        Assert.Equal(10m, Line(cart, Parsnips).GetProperty("priceSeen").GetDecimal());
        Assert.Equal(24m, Line(cart, Parsnips).GetProperty("total").GetDecimal());
        Assert.Equal("ShortStock", Line(cart, Bread).GetProperty("problem").GetString());
        Assert.Equal(1, Line(cart, Bread).GetProperty("left").GetInt32());
        Assert.Equal("BelowMinimum", Line(cart, Carrots).GetProperty("problem").GetString());
        Assert.Equal(94m, cart.GetProperty("total").GetDecimal());

        // The marker stays while other lines change, until the buyer sets this quantity again.
        Assert.Null(await SetAsync(Bob, Bread, 1));
        Assert.Equal(10m, Line(await CartAsync(Bob), Parsnips).GetProperty("priceSeen").GetDecimal());
        Assert.Null(await SetAsync(Bob, Parsnips, 2));
        Assert.Equal(JsonValueKind.Null, Line(await CartAsync(Bob), Parsnips).GetProperty("priceSeen").ValueKind);

        await ChangeProductAsync(Bread, product => product.Available = 0);
        await ChangeProductAsync(Carrots, product => product.State = ProductState.Paused);
        cart = await CartAsync(Bob);
        Assert.Equal("SoldOut", Line(cart, Bread).GetProperty("problem").GetString());
        Assert.Equal("Withdrawn", Line(cart, Carrots).GetProperty("problem").GetString());
        Assert.Equal("Carrots", Line(cart, Carrots).GetProperty("name").GetString());
        Assert.Equal(24m, cart.GetProperty("total").GetDecimal());
        Assert.Contains("isn't for sale", await SetAsync(Bob, Carrots, 6));

        await WithAsync<CommerceDbContext, int>(db => db.Businesses.Where(business => business.Id == Farm)
            .ExecuteUpdateAsync(set => set.SetProperty(business => business.IsHidden, true)));
        cart = await CartAsync(Bob);
        Assert.Equal(JsonValueKind.Null, cart.GetProperty("sellers")[0].GetProperty("name").ValueKind);
        Assert.Equal(0m, cart.GetProperty("total").GetDecimal());
        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, Carrots));
    }

    [Fact]
    public async Task Should_LoseNothing_When_TwoTabsChangeTheSameCart()
    {
        string?[] errors = await Task.WhenAll(AddAsync(Bob, Carrots, 5), AddAsync(Bob, Parsnips, 1));
        Assert.All(errors, Assert.Null);
        Assert.Equal(2, await CountAsync(Bob));
        errors = await Task.WhenAll(AddAsync(Bob, Parsnips, 1), AddAsync(Bob, Parsnips, 1));
        Assert.All(errors, Assert.Null);
        Assert.Equal(3, Line(await CartAsync(Bob), Parsnips).GetProperty("quantity").GetInt32());
    }

    [Fact]
    public async Task Should_LimitHowManyProductsFitInACart()
    {
        Assert.Null(await AddAsync(Bob, Bread, 1));
        await WithAsync<OrderingDbContext, int>(async db =>
        {
            Cart cart = await db.Carts.SingleAsync();
            for (int i = 1; i < Cart.LineLimit; i++)
                db.CartLines.Add(new CartLine
                {
                    CartId = cart.Id, ProductId = Guid.NewGuid(), BusinessId = Farm, Name = "Old", Unit = "box", Quantity = 1
                });
            return await db.SaveChangesAsync();
        });
        Assert.Contains("already has 100 products", await AddAsync(Bob, Parsnips, 1));
        Assert.Null(await AddAsync(Bob, Bread, 1));
    }

    [Fact]
    public async Task Should_ExportAndEraseCarts_And_TakeALeavingSellersProductsOutOfOthers()
    {
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Null(await AddAsync(Bob, Bread, 2));
        SwitchTo(Alice, "Customer");
        Assert.Null(await AddAsync(Alice, Bread, 1));
        Guid bob = await MemberIdAsync(Bob), alice = await MemberIdAsync(Alice);

        await using (AsyncServiceScope scope = Services.CreateAsyncScope())
        {
            OrderingData data = scope.ServiceProvider.GetServices<IMemberDataSource>().OfType<OrderingData>().Single();
            var subject = new ExportedMember(bob, "test-account");
            PendingExportSections pending = await data.CollectAsync(subject, CancellationToken.None);
            IMemberDirectory directory = scope.ServiceProvider.GetRequiredService<IMemberDirectory>();
            ExportedNames names = await directory.FindExportedNamesAsync(subject, pending.MemberIds, CancellationToken.None);
            ExportSection section = pending.Build(names).Single(part => part.Key == "carts");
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
}
