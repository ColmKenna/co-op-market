using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Buyers come back to a cart that expired, or order the same again.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class CartReturnTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    [Fact]
    public async Task Should_KeepAnExpiredCartAside_Until_TheBuyerReopensIt()
    {
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Null(await AddAsync(Bob, Bread, 1));
        Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        Assert.False(await IsExpiredAsync());
        Assert.Equal(2, await CountAsync(Bob));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await ChangeProductAsync(Carrots, product => product.State = ProductState.Paused);

        JsonElement cart = await CartAsync(Bob);
        Assert.True(cart.GetProperty("isExpired").GetBoolean());
        Assert.True(cart.GetProperty("canReopen").GetBoolean());
        Assert.Equal(0, await CountAsync(Bob));
        Assert.Empty((await ReviewAsync(Bob, "Cork")).GetProperty("sellers").EnumerateArray());

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent], await Task.WhenAll(ReopenAsync(), ReopenAsync()));
        Assert.False(await IsExpiredAsync());
        Assert.Equal(2, await CountAsync(Bob));
        Assert.Equal("Withdrawn", Line(await CartAsync(Bob), Carrots).GetProperty("problem").GetString());
        Clock.Advance(TimeSpan.FromDays(29));
        Assert.False(await IsExpiredAsync());
    }

    [Fact]
    public async Task Should_OnlyCopyWhatCanBeBought_When_TheCartIsTooOldToReopen()
    {
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Null(await AddAsync(Bob, Bread, 3));
        Assert.Null(await AddAsync(Bob, Parsnips, 1));
        await ChangeProductAsync(Carrots, product => product.State = ProductState.Paused);
        await ChangeProductAsync(Bread, product => product.Available = 2);
        Clock.Advance(TimeSpan.FromDays(90));
        Assert.False((await CartAsync(Bob)).GetProperty("canReopen").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await ReopenAsync());
        Assert.True(await IsExpiredAsync());

        JsonElement copy = await CopiedAsync(Bob.PostAsync($"{Path}/repair", null));
        Assert.Equal(2, copy.GetProperty("count").GetInt32());
        Assert.Equal(["Carrots"], copy.GetProperty("leftOut").EnumerateArray().Select(name => name.GetString()));
        JsonElement bread = Assert.Single(copy.GetProperty("changed").EnumerateArray());
        Assert.Equal((3, 2), (bread.GetProperty("wanted").GetInt32(), bread.GetProperty("quantity").GetInt32()));
        Assert.False(await IsExpiredAsync());
        Assert.Equal(2, await CountAsync(Bob));
    }

    [Fact]
    public async Task Should_KeepWhatWasThere_When_TheBuyerAddsToAnExpiredCart()
    {
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Clock.Advance(TimeSpan.FromDays(45));
        Assert.Null(await AddAsync(Bob, Bread, 1));
        Assert.False(await IsExpiredAsync());
        Assert.Equal(2, await CountAsync(Bob));
    }

    [Fact]
    public async Task Should_CopyAnOrderAtTodaysPrices_And_LeaveTheOrderAsItIs()
    {
        Guid id = await OrderAsync(Carrots, 5);
        string before = await Bob.GetStringAsync($"{OrdersPath}/{id}");
        await ChangeProductAsync(Carrots, product => product.UnitPrice = 20m);
        // It is in the cart once, however often they ask.
        await Task.WhenAll(AgainAsync(Bob, id), AgainAsync(Bob, id));
        JsonElement line = Line(await CartAsync(Bob), Carrots);
        Assert.Equal(5, line.GetProperty("quantity").GetInt32());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("priceSeen").ValueKind);
        Assert.Equal(before, await Bob.GetStringAsync($"{OrdersPath}/{id}"));

        // More than that in the cart stays.
        Assert.Null(await SetAsync(Bob, Carrots, 8));
        Assert.Equal(0, (await CopiedAsync(AgainAsync(Bob, id))).GetProperty("changed").GetArrayLength());
        Assert.Equal(8, Line(await CartAsync(Bob), Carrots).GetProperty("quantity").GetInt32());

        // Another role has its own cart and prices.
        SwitchTo(Bob, "Retailer");
        Assert.Equal(1, (await CopiedAsync(AgainAsync(Bob, id))).GetProperty("count").GetInt32());
        Assert.Equal("Excludes VAT", Line(await CartAsync(Bob), Carrots).GetProperty("vatLabel").GetString());
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(AgainAsync(Carol, id)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(AgainAsync(Alice, id)));
    }

    [Fact]
    public async Task Should_SayWhatCouldNotBeCopied()
    {
        Guid id = await OrderAsync(Carrots, 5);
        // Five are reserved for the order itself.
        await ChangeProductAsync(Carrots, product => (product.Available, product.MinimumOrderQuantity) = (8, 2));
        JsonElement changed = Assert.Single(
            (await CopiedAsync(AgainAsync(Bob, id))).GetProperty("changed").EnumerateArray());
        Assert.Equal(3, changed.GetProperty("quantity").GetInt32());
        Assert.Equal(3, Line(await CartAsync(Bob), Carrots).GetProperty("quantity").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(Bob, Carrots));

        await ChangeProductAsync(Carrots, product => product.MinimumOrderQuantity = 4);
        JsonElement copy = await CopiedAsync(AgainAsync(Bob, id));
        Assert.Equal(0, copy.GetProperty("count").GetInt32());
        Assert.Equal("Carrots", Assert.Single(copy.GetProperty("leftOut").EnumerateArray()).GetString());
        Assert.Equal(0, await CountAsync(Bob));
    }

    private async Task<bool> IsExpiredAsync() => (await CartAsync(Bob)).GetProperty("isExpired").GetBoolean();

    private Task<HttpStatusCode> ReopenAsync() => StatusOfAsync(Bob.PostAsync($"{Path}/reopening", null));

    private static Task<HttpResponseMessage> AgainAsync(HttpClient client, Guid order) =>
        client.PostAsync($"{Path}/orders/{order}", null);

    private static async Task<JsonElement> CopiedAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
