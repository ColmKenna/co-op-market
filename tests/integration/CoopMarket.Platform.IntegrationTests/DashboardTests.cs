using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>What sellers and retailers see on their home page.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class DashboardTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    private const string Sales = $"{OrdersPath}/sales";
    private const string Purchases = $"{OrdersPath}/purchases";
    private const string Wholesalers = $"{OrdersPath}/suggested-wholesalers";
    private const string CustomerDashboard = $"{OrdersPath}/customer-dashboard";
    private const string LowStock = "/api/v1/catalogue/me/low-stock";

    [Fact]
    public async Task Should_ShowTheOldestWaitingOrders_And_HowManyThereAre()
    {
        List<Guid> orders = [];
        for (int i = 0; i < 6; i++)
        {
            orders.Add(await OrderAsync(Parsnips, 1));
            Clock.Advance(TimeSpan.FromMinutes(1));
        }

        JsonElement sales = await ReadAsync(Alice, Sales);
        Assert.Equal(6, sales.GetProperty("waitingCount").GetInt32());
        Assert.Equal(orders.Take(5), Ids(sales.GetProperty("waiting")));

        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, orders[0], new { status = "Processing" }));
        sales = await ReadAsync(Alice, Sales);
        Assert.Equal(5, sales.GetProperty("waitingCount").GetInt32());
        Assert.Equal(orders.Skip(1), Ids(sales.GetProperty("waiting")));
        Assert.Equal(0, (await ReadAsync(Carol, Sales)).GetProperty("waitingCount").GetInt32());
    }

    [Fact]
    public async Task Should_CompareRevenueWithTheSameDaysOfLastMonth_And_LeaveOutWhatWasCancelled()
    {
        // A box of parsnips costs €10 without VAT, and delivery to Cork €12.30 with 23% VAT.
        Clock.Advance(At(2026, 8, 5) - Clock.GetUtcNow());
        await OrderAsync(Parsnips, 2);
        Clock.Advance(At(2026, 8, 20) - Clock.GetUtcNow());
        await OrderAsync(Parsnips, 9);
        Clock.Advance(At(2026, 9, 6) - Clock.GetUtcNow());
        Guid cancelled = await OrderAsync(Carrots, 10);
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, cancelled, new { status = "Cancelled", reason = "None left" }));
        await OrderAsync(Parsnips, 1);
        Guid credited = await OrderAsync(Carrots, 5);
        await OrderAsync(Parsnips, 5);
        using HttpResponseMessage note = await Alice.PutAsJsonAsync(
            $"{OrdersPath}/{credited}/credit-notes/{Guid.NewGuid()}", new { amount = 12.30m, reason = "Bruised" });
        note.EnsureSuccessStatusCode();

        JsonElement sales = await ReadAsync(Alice, Sales);
        Assert.Equal(30m, sales.GetProperty("revenueBefore").GetDecimal());
        Assert.Equal(20m + 60m + 60m - 10m, sales.GetProperty("revenue").GetDecimal());
        Assert.Equal(
            [("Parsnips", 6), ("Carrots", 5)],
            sales.GetProperty("bestSellers").EnumerateArray().Select(
                product => (product.GetProperty("name").GetString()!, product.GetProperty("quantity").GetInt32())));
    }

    [Fact]
    public async Task Should_ShowWhatIsForSaleAndRunningOut_LowestFirst()
    {
        await ChangeProductAsync(Carrots, product => product.Available = 9);
        await ChangeProductAsync(Parsnips, product => product.Available = 0);
        JsonElement low = await ReadAsync(Alice, LowStock);
        Assert.Equal(2, low.GetProperty("count").GetInt32());
        Assert.Equal(
            [("Parsnips", 0, 10), ("Carrots", 9, 10)],
            low.GetProperty("products").EnumerateArray().Select(product => (
                product.GetProperty("name").GetString()!, product.GetProperty("sellable").GetInt32(),
                product.GetProperty("lowStockThreshold").GetInt32())));

        await ChangeProductAsync(Parsnips, product => product.State = ProductState.Paused);
        Assert.Equal(1, (await ReadAsync(Alice, LowStock)).GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(AsAsync(Alice, "Customer", LowStock)));
    }

    [Fact]
    public async Task Should_PutWhatIsMostUrgentFirst_ForARetailer()
    {
        Guid delivered = await OrderAsync(Parsnips, 1), late = await OrderAsync(Parsnips, 2), older = await OrderAsync(Parsnips, 3);
        await SendAsync(Alice, older);
        Clock.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(Alice, delivered);

        JsonElement shown = await ReadAsync(Bob, Purchases, "Retailer");
        Assert.Equal(0, shown.GetProperty("pendingCount").GetInt32());
        Assert.Equal(delivered, shown.GetProperty("onItsWay").GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, delivered, new { status = "Delivered" }));
        shown = await ReadAsync(Bob, Purchases, "Retailer");
        Assert.Equal([("Confirm", delivered)], Pending(shown));
        Assert.Equal(older, shown.GetProperty("onItsWay").GetProperty("id").GetGuid());

        // Private customers pay at once here, so everything is late two days later.
        Clock.Advance(TimeSpan.FromDays(2));
        await WithAsync<CoopMarket.Api.Modules.Ordering.LatePayments, int>(async payments =>
        {
            await payments.CheckAsync(CancellationToken.None);
            return 0;
        });
        shown = await ReadAsync(Bob, Purchases, "Retailer");
        Assert.Equal([("Pay", delivered), ("Pay", late), ("Pay", older)], Pending(shown));
        Assert.Equal(0, (await ReadAsync(Carol, Purchases)).GetProperty("pendingCount").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(AsAsync(Bob, "Customer", Purchases)));
    }

    [Fact]
    public async Task Should_AskTheSideThatDidNotWriteLast_InADispute()
    {
        Guid order = await OrderAsync(Bread, 1, Bakery);
        Assert.Equal([("Send", order)], Pending(await ReadAsync(Carol, Purchases)));
        await SendAsync(Carol, order);
        Assert.Empty(Pending(await ReadAsync(Carol, Purchases)));

        await WriteAsync(Bob);
        Assert.Equal([("Answer", order)], Pending(await ReadAsync(Carol, Purchases)));
        Assert.Empty(Pending(await ReadAsync(Bob, Purchases, "Retailer")));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await WriteAsync(Carol);
        Assert.Empty(Pending(await ReadAsync(Carol, Purchases)));
        Assert.Equal([("Answer", order)], Pending(await ReadAsync(Bob, Purchases, "Retailer")));

        async Task WriteAsync(HttpClient client)
        {
            using HttpResponseMessage response = await client.PutAsJsonAsync(
                $"{OrdersPath}/{order}/dispute/messages/{Guid.NewGuid()}", new { text = "It is stale" });
            response.EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Should_SuggestWholesalersThatDeliverToTheRetailer()
    {
        // Carol's bakery is in Cork. Bob never said where he is.
        JsonElement shown = await ReadAsync(Carol, Wholesalers);
        Assert.Equal("Cork", shown.GetProperty("county").GetString());
        JsonElement farm = Assert.Single(shown.GetProperty("wholesalers").EnumerateArray());
        Assert.Equal((Farm, "Market farm", 2), (
            farm.GetProperty("id").GetGuid(), farm.GetProperty("name").GetString(), farm.GetProperty("products").GetInt32()));

        await DeliverAsync(Farm, collection: true, ("Kerry", 20m));
        Assert.Empty((await ReadAsync(Carol, Wholesalers)).GetProperty("wholesalers").EnumerateArray());
        shown = await ReadAsync(Bob, Wholesalers, "Retailer");
        Assert.Equal((JsonValueKind.Null, 1), (shown.GetProperty("county").ValueKind, shown.GetProperty("wholesalers").GetArrayLength()));

        await ChangeProductAsync(Carrots, product => product.Available = 0);
        await ChangeProductAsync(Parsnips, product => product.State = ProductState.Draft);
        Assert.Empty((await ReadAsync(Bob, Wholesalers, "Retailer")).GetProperty("wholesalers").EnumerateArray());
        await ChangeProductAsync(Parsnips, product => product.State = ProductState.Active);
        await WithAsync<CommerceDbContext, int>(async db =>
        {
            (await db.Businesses.FindAsync(Farm))!.IsHidden = true;
            return await db.SaveChangesAsync();
        });
        Assert.Empty((await ReadAsync(Bob, Wholesalers, "Retailer")).GetProperty("wholesalers").EnumerateArray());
    }

    [Fact]
    public async Task Should_ReturnCustomerDashboardWithCategoriesPicksAndRetailers()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(AsAsync(Alice, "Wholesaler", CustomerDashboard)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(AsAsync(Carol, "Retailer", CustomerDashboard)));

        JsonElement initial = await ReadAsync(Bob, CustomerDashboard, "Customer");
        Assert.Equal(0, initial.GetProperty("orderCount").GetInt32());
        Assert.NotEmpty(initial.GetProperty("categories").EnumerateArray());
        Assert.NotEmpty(initial.GetProperty("picks").EnumerateArray());
        JsonElement bakery = Assert.Single(initial.GetProperty("retailers").EnumerateArray());
        Assert.Equal(Bakery, bakery.GetProperty("id").GetGuid());
        Assert.True(bakery.GetProperty("products").GetInt32() >= 1);

        Guid order = await OrderAsync(Bread, 1, Bakery);
        await SendAsync(Carol, order);

        JsonElement afterOrder = await ReadAsync(Bob, CustomerDashboard, "Customer");
        Assert.Equal(1, afterOrder.GetProperty("orderCount").GetInt32());
        JsonElement purchases = afterOrder.GetProperty("purchases");
        Assert.Equal(0, purchases.GetProperty("pendingCount").GetInt32());
        Assert.Equal(order, purchases.GetProperty("onItsWay").GetProperty("id").GetGuid());
    }

    private async Task SendAsync(HttpClient seller, Guid order)
    {
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(seller, order, new { status = "Processing" }));
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(seller, order, new { status = "Dispatched", expectedOn = Today }));
    }

    private string Today => CoopMarket.Api.Places.Ireland.Today(Clock).ToString("yyyy-MM-dd");

    private static DateTimeOffset At(int year, int month, int day) => new(year, month, day, 12, 0, 0, TimeSpan.Zero);

    private static async Task<JsonElement> ReadAsync(HttpClient client, string path, string? role = null)
    {
        if (role is not null)
            SwitchTo(client, role);
        return await client.GetFromJsonAsync<JsonElement>(path);
    }

    private static Task<HttpResponseMessage> AsAsync(HttpClient client, string role, string path)
    {
        SwitchTo(client, role);
        return client.GetAsync(path);
    }

    private static IEnumerable<Guid> Ids(JsonElement orders) =>
        orders.EnumerateArray().Select(order => order.GetProperty("id").GetGuid());

    private static (string, Guid)[] Pending(JsonElement shown) =>
    [
        .. shown.GetProperty("pending").EnumerateArray().Select(found =>
            (found.GetProperty("task").GetString()!, found.GetProperty("order").GetProperty("id").GetGuid()))
    ];
}
