using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Sellers move orders on, and both sides find them in their lists.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class FulfilmentTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    [Fact]
    public async Task Should_GoFromPlacedToDelivered_And_TellTheBuyerEachTime()
    {
        Guid id = await OrderAsync(Carrots, 5);
        Assert.Equal(HttpStatusCode.Conflict, await MoveAsync(Alice, id, new { status = "Dispatched", expectedOn = "2026-07-09" }));
        Assert.Equal(HttpStatusCode.Conflict, await MoveAsync(Alice, id, new { status = "Delivered" }));
        Assert.Equal(HttpStatusCode.NotFound, await MoveAsync(Bob, id, new { status = "Processing" }));
        Assert.Equal(HttpStatusCode.NotFound, await MoveAsync(Carol, id, new { status = "Processing" }));

        HttpStatusCode[] answers = await Task.WhenAll(
            Enumerable.Range(0, 3).Select(_ => MoveAsync(Alice, id, new { status = "Processing" })));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal((25, 5), await StockAsync(Carrots));
        Assert.Equal(["expectedOn"], await ErrorsAsync(PutAsync(Alice, id, new { status = "Dispatched" })));
        Assert.Equal(["courier", "expectedOn", "tracking"], await ErrorsAsync(PutAsync(
            Alice, id,
            new { status = "Dispatched", expectedOn = "2026-06-30", courier = new string('x', 61), tracking = new string('x', 61) })));

        answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SendAsync("AB12")));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal((20, 0), await StockAsync(Carrots));
        // A correction is not worth another alert.
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("AB123"));
        Assert.Equal(HttpStatusCode.Conflict, await MoveAsync(Alice, id, new { status = "Cancelled", reason = "Too late" }));
        Assert.Single(await UnfinishedAsync(Bob));
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Delivered" }));
        Assert.Equal((20, 0), await StockAsync(Carrots));

        JsonElement order = await Bob.GetFromJsonAsync<JsonElement>($"{OrdersPath}/{id}");
        Assert.Equal("AB123", order.GetProperty("tracking").GetString());
        Assert.Equal(
            ["Processing", "Dispatched", "Delivered"],
            order.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("status").GetString()));
        JsonElement[] alerts = [.. (await AlertsAsync(Bob)).Where(alert => alert.GetProperty("subjectId").GetGuid() == id)];
        long number = order.GetProperty("number").GetInt64();
        Assert.Equal(
            [
                $"Market farm is preparing order {number}",
                $"Order {number} from Market farm is on its way, expected on 9 July 2026, An Post, AB12",
                $"Order {number} from Market farm was delivered"
            ],
            alerts.Select(alert => alert.GetProperty("title").GetString()).Order());
        Assert.All(alerts, alert => Assert.Equal(JsonValueKind.Null, alert.GetProperty("actorName").ValueKind));

        Task<HttpStatusCode> SendAsync(string tracking) => MoveAsync(
            Alice, id, new { status = "Dispatched", expectedOn = "2026-07-09", courier = " An Post ", tracking });
    }

    [Fact]
    public async Task Should_VoidTheInvoiceAndFreeTheStock_When_TheSellerCancels()
    {
        Guid id = await OrderAsync(Carrots, 5);
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Processing" }));
        Assert.Equal(["reason"], await ErrorsAsync(PutAsync(Alice, id, new { status = "Cancelled", reason = " " })));
        HttpStatusCode[] answers = await Task.WhenAll(
            Enumerable.Range(0, 3).Select(_ => MoveAsync(Alice, id, new { status = "Cancelled", reason = "Frost" })));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal((25, 0), await StockAsync(Carrots));
        JsonElement order = await Bob.GetFromJsonAsync<JsonElement>($"{OrdersPath}/{id}");
        Assert.Equal("Frost", order.GetProperty("cancelReason").GetString());
        Assert.Equal("Void", order.GetProperty("invoice").GetProperty("status").GetString());
        Assert.Empty(await UnfinishedAsync(Bob));
        Assert.Equal(HttpStatusCode.Conflict, await MoveAsync(Alice, id, new { status = "Processing" }));

        // They owe nothing any more, and nobody asks them to pay.
        JsonElement buyer = (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/credit")).GetProperty("buyers")[0];
        Assert.Equal(0m, buyer.GetProperty("owed").GetDecimal());
        await WithAsync<DocumentMailer, int>(async mailer =>
        {
            await mailer.SendWaitingAsync(CancellationToken.None);
            return 0;
        });
        Assert.Equal("credit-note-000001.pdf", Assert.Single(EmailSender.Sent, email => email.Attachment is not null).Attachment!.FileName);
        Assert.Contains("Frost", await ExportAsync(await MemberIdAsync(Bob), "ordersPlaced"));
        // The number is not used again.
        await OrderAsync(Carrots, 5);
        Assert.Equal("1, 2", await InvoiceNumbersAsync(Farm));
    }

    [Fact]
    public async Task Should_SayWhenToCollect_And_WorkAfterTheProductIsGone()
    {
        Guid id = await OrderAsync(Bread, 1, Bakery);
        await WithAsync<CatalogueDbContext, int>(db => db.Products.Where(product => product.Id == Bread).ExecuteDeleteAsync());
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Carol, id, new { status = "Processing" }));
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Carol, id, new { status = "Dispatched", expectedOn = "2026-07-02" }));
        Assert.Contains(await AlertsAsync(Bob), alert => alert.GetProperty("title").GetString()!.EndsWith(
            "from Village bakery from 2 July 2026", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Should_ListAndFilterForBothSides()
    {
        Guid carrots = await OrderAsync(Carrots, 5);
        // Half past midnight on 3 July in Ireland, and still 2 July in UTC.
        Clock.Advance(new DateTimeOffset(2026, 7, 2, 23, 30, 0, TimeSpan.Zero) - Clock.GetUtcNow());
        Guid bread = await OrderAsync(Bread, 1);
        await MoveAsync(Alice, carrots, new { status = "Cancelled", reason = "Frost" });

        Assert.Equal([bread, carrots], await ListAsync(Bob, ""));
        using (var counter = new SqlCommandCounter())
        {
            Assert.Equal([carrots], await ListAsync(Alice, "?received=true"));
            Assert.Single(counter.Commands, sql => sql.Contains("FROM [commerce].[Businesses]"));
        }
        Assert.Empty(await ListAsync(Alice, ""));
        var empty = await Bob.GetFromJsonAsync<JsonElement>($"{OrdersPath}?received=true");
        Assert.Empty(empty.GetProperty("orders").EnumerateArray());
        Assert.False(empty.GetProperty("hasMore").GetBoolean());
        Assert.All(empty.GetProperty("invoiceCounts").EnumerateArray(), item =>
            Assert.Equal(0, item.GetProperty("count").GetInt32()));
        Assert.Equal([carrots], await ListAsync(Bob, "?search=farm"));
        Assert.Empty(await ListAsync(Bob, "?search=%25"));
        Assert.Equal([carrots], await ListAsync(Alice, "?received=true&search=byrne"));
        Assert.Equal([carrots], await ListAsync(Bob, "?status=Cancelled"));
        Assert.Equal([bread], await ListAsync(Bob, "?invoice=Unpaid"));
        Assert.Equal([bread], await ListAsync(Bob, "?from=2026-07-03"));
        Assert.Equal([carrots], await ListAsync(Bob, "?to=2026-07-02"));
        long number = (await Bob.GetFromJsonAsync<JsonElement>($"{OrdersPath}/{bread}")).GetProperty("number").GetInt64();
        Assert.Equal([bread], await ListAsync(Bob, $"?search={number}"));
        Assert.Equal(["from", "page", "to"], await ErrorsAsync(Bob.GetAsync($"{OrdersPath}?from=x&to=9999-12-31&page=0")));
    }

    [Fact]
    public async Task Should_ShowPagesOf25()
    {
        Guid id = await OrderAsync(Parsnips, 1);
        await WithAsync<OrderingDbContext, int>(async db =>
        {
            Order first = await db.Orders.AsNoTracking().SingleAsync(order => order.Id == id);
            db.Orders.AddRange(Enumerable.Range(1, 25).Select(day => new Order
            {
                Id = Guid.NewGuid(), CheckoutId = Guid.NewGuid(), BusinessId = first.BusinessId, BuyerId = first.BuyerId,
                Seller = first.Seller, Buyer = first.Buyer, PlacedAtUtc = first.PlacedAtUtc.AddDays(day),
                Invoice = new Invoice { BusinessId = first.BusinessId, BuyerId = first.BuyerId, Number = 100 + day }
            }));
            return await db.SaveChangesAsync();
        });
        JsonElement page = await Bob.GetFromJsonAsync<JsonElement>(OrdersPath);
        Assert.Equal(25, page.GetProperty("orders").GetArrayLength());
        Assert.True(page.GetProperty("hasMore").GetBoolean());
        Assert.Equal([id], await ListAsync(Bob, "?page=2"));
    }

    private static async Task<Guid[]> ListAsync(HttpClient client, string query) =>
    [
        .. (await client.GetFromJsonAsync<JsonElement>($"{OrdersPath}{query}")).GetProperty("orders").EnumerateArray()
            .Select(order => order.GetProperty("id").GetGuid())
    ];

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid id, object input) =>
        client.PutAsJsonAsync($"{OrdersPath}/{id}/status", input);
}
