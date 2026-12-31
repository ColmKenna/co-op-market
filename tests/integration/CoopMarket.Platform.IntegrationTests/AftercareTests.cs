using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Buyers confirm that an order arrived, dispute it, or change their mind.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class AftercareTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    [Fact]
    public async Task Should_CompleteTheOrder_When_TheBuyerConfirmsReceipt()
    {
        Guid id = await OrderAsync(Carrots, 5);
        Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(Bob, id));
        await SendAsync(id);
        Assert.Equal(HttpStatusCode.NotFound, await ConfirmAsync(Alice, id));
        Assert.Equal(HttpStatusCode.NotFound, await ConfirmAsync(Carol, id));
        // The seller never said that it was delivered, but the buyer has it.
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ConfirmAsync(Bob, id)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        JsonElement order = await OrderOfAsync(Bob, id);
        Assert.Equal("Completed", order.GetProperty("status").GetString());
        Assert.Equal("2026-07-01", order.GetProperty("deliveredOn").GetString());
        Assert.False(order.GetProperty("canDispute").GetBoolean());
        Assert.Single(await TitlesAsync(Alice, id), title => title.EndsWith("arrived", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, id, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, await MoveAsync(Alice, id, new { status = "Delivered" }));
    }

    [Fact]
    public async Task Should_CompleteTheOrder_14DaysAfterDelivery()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await SendAsync(id);
        await MoveAsync(Alice, id, new { status = "Delivered" });
        // Move the clock without also waking the hosted worker. Only the two measured checks should compete.
        Clock.AdjustTime(new DateTimeOffset(2026, 7, 15, 22, 59, 0, TimeSpan.Zero));
        await CheckAsync();
        Assert.Equal("Delivered", await StatusAsync(id));
        Clock.AdjustTime(new DateTimeOffset(2026, 7, 15, 23, 0, 0, TimeSpan.Zero));
        using (var sql = new SqlCommandCounter(currentFlowOnly: true))
        {
            await Task.WhenAll(CheckAsync(), CheckAsync());
            Assert.Contains(sql.Commands, cmd => cmd.Contains("UPDLOCK"));
            Assert.DoesNotContain(sql.Commands, cmd => cmd.Contains("[BuyerAccounts]") ||
                cmd.Contains("[OrderLines]") || cmd.Contains("[Invoices]") || cmd.Contains("[DisputeMessages]"));
        }
        Assert.Equal("Completed", await StatusAsync(id));
        Assert.Single(
            (await OrderOfAsync(Bob, id)).GetProperty("steps").EnumerateArray(),
            step => step.GetProperty("status").GetString() == "Completed");
        Assert.False((await OrderOfAsync(Bob, id)).GetProperty("canWithdraw").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Bob, id, Guid.NewGuid(), 0));
    }

    [Fact]
    public async Task Should_LetBothSidesWrite_And_StopOverdueReminders_Until_TheDisputeIsClosed()
    {
        // Due on 1 July.
        Guid id = await OrderAsync(Carrots, 5), first = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, id, first));
        await SendAsync(id);
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Alice, id, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, await WriteAsync(Carol, id, Guid.NewGuid()));
        Assert.Equal(["message"], await ErrorsAsync(PutMessageAsync(Bob, id, first, " ")));
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => WriteAsync(Bob, id, first)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, id, first, "Something else"));
        Assert.Equal(HttpStatusCode.Conflict, await ConfirmAsync(Bob, id));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(Alice, id, Guid.NewGuid(), "How many?"));
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Delivered" }));

        await GoToAsync(new DateTimeOffset(2026, 7, 20, 11, 0, 0, TimeSpan.Zero));
        Assert.Equal("Delivered", await StatusAsync(id));
        Assert.Equal("Unpaid", (await InvoiceAsync(id)).Status);
        JsonElement messages = (await OrderOfAsync(Alice, id)).GetProperty("dispute").GetProperty("messages");
        Assert.Equal(
            ["Two boxes are missing", "How many?"], messages.EnumerateArray().Select(message => message.GetProperty("text").GetString()));
        Assert.Equal([false, true], messages.EnumerateArray().Select(message => message.GetProperty("isYours").GetBoolean()));
        Assert.Contains("How many?", await ExportAsync(await MemberIdAsync(Bob), "ordersPlaced"));

        Assert.Equal(HttpStatusCode.NotFound, await CloseAsync(Alice, id));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, id));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(Bob, id));
        Assert.Equal("Completed", await StatusAsync(id));
        Assert.Equal(HttpStatusCode.Conflict, await WriteAsync(Bob, id, Guid.NewGuid()));
        string[] seller = await TitlesAsync(Alice, id);
        Assert.Single(seller, title => title.Contains("something is wrong"));
        Assert.Single(seller, title => title.EndsWith("is settled", StringComparison.Ordinal));
        Assert.Single(await TitlesAsync(Bob, id), title => title.StartsWith("Market farm wrote to you", StringComparison.Ordinal));

        // The 19 days of the dispute don't count, so today is the last day to pay.
        Assert.Equal("Unpaid", (await InvoiceAsync(id)).Status);
        await GoToAsync(new DateTimeOffset(2026, 7, 21, 11, 0, 0, TimeSpan.Zero));
        Assert.Equal("Overdue", (await InvoiceAsync(id)).Status);
    }

    [Fact]
    public async Task Should_WarnAndCloseTheDispute_When_NobodyWrites()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await SendAsync(id);
        await WriteAsync(Bob, id, Guid.NewGuid());
        await GoToAsync(new DateTimeOffset(2026, 7, 23, 11, 0, 0, TimeSpan.Zero));
        Assert.DoesNotContain(await TitlesAsync(Bob, id), title => title.Contains("closes in 7 days"));
        await GoToAsync(new DateTimeOffset(2026, 7, 24, 11, 0, 0, TimeSpan.Zero));
        await CheckAsync();
        Assert.Single(await TitlesAsync(Bob, id), title => title.Contains("closes in 7 days"));
        Assert.Single(await TitlesAsync(Alice, id), title => title.Contains("closes in 7 days"));

        // A message starts the 30 days again.
        await WriteAsync(Alice, id, Guid.NewGuid(), "I am looking for them");
        await GoToAsync(new DateTimeOffset(2026, 7, 31, 11, 0, 0, TimeSpan.Zero));
        Assert.Equal("Dispatched", await StatusAsync(id));
        await GoToAsync(new DateTimeOffset(2026, 8, 16, 11, 0, 0, TimeSpan.Zero));
        await GoToAsync(new DateTimeOffset(2026, 8, 22, 11, 0, 0, TimeSpan.Zero));
        Assert.Equal("Dispatched", await StatusAsync(id));
        await GoToAsync(new DateTimeOffset(2026, 8, 23, 11, 0, 0, TimeSpan.Zero));
        await CheckAsync();
        Assert.Equal("Completed", await StatusAsync(id));
        Assert.False((await OrderOfAsync(Bob, id)).GetProperty("dispute").GetProperty("isClosedByBuyer").GetBoolean());
        Assert.Single(await TitlesAsync(Bob, id), title => title.Contains("nobody wrote for 30 days"));
    }

    [Fact]
    public async Task Should_FreeTheStockAndCancel_When_TheBuyerWithdrawsBeforeItIsSent()
    {
        (Guid id, decimal[] lines) = await OrderTwoAsync();
        var first = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, await WithdrawAsync(Alice, id, first, 0));
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Bob, id, first, 0, 9));
        Assert.Equal(["positions"], await ErrorsAsync(PutWithdrawalAsync(Bob, id, first)));
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => WithdrawAsync(Bob, id, first, 0)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Bob, id, first, 1));
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Bob, id, Guid.NewGuid(), 0));
        Assert.Equal((25, 0), await StockAsync(Carrots));
        Assert.Equal(1, await ReservedAsync(Parsnips));
        // They still pay for delivery, because something is delivered.
        Assert.Equal(("Unpaid", lines[1] + 12.30m), await InvoiceAsync(id));
        Assert.Equal("Placed", await StatusAsync(id));

        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Bob, id, Guid.NewGuid(), 1));
        Assert.Equal(0, await ReservedAsync(Parsnips));
        Assert.Equal((25, 0), await StockAsync(Carrots));
        Assert.Equal(("Void", 0m), await InvoiceAsync(id));
        Assert.Equal("Cancelled", await StatusAsync(id));
        Assert.Equal(2, (await TitlesAsync(Alice, id)).Count(title => title.Contains("changed their mind")));

        await SendDocumentsAsync();
        ApiEmailMessage[] confirmations =
            [.. EmailSender.Sent.Where(email => email.Subject.StartsWith("You withdrew from your purchase", StringComparison.Ordinal))];
        Assert.Equal(2, confirmations.Length);
        Assert.All(confirmations, email => Assert.Equal(("bob@example.com", null), (email.To, email.Attachment)));
        Assert.Contains(confirmations, email => email.Body.Contains("on 1 July 2026 at 13:00") && email.Body.Contains("Carrots") &&
                                                email.Body.Contains("nothing to send back"));
    }

    [Fact]
    public async Task Should_KeepTheRestReserved_When_TheSellerSendsWhatIsLeft()
    {
        (Guid id, _) = await OrderTwoAsync();
        await WithdrawAsync(Bob, id, Guid.NewGuid(), 0);
        await SendAsync(id);
        Assert.Equal((25, 0), await StockAsync(Carrots));
        Assert.Equal(0, await ReservedAsync(Parsnips));
    }

    [Fact]
    public async Task Should_CreditEverythingLeft_When_TheBuyerWithdrawsAfterDelivery()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await PutNoteAsync(id, 10m);
        await SendAsync(id);
        await ConfirmAsync(Bob, id);
        // The right is there until the end of 15 July in Ireland, also after confirming receipt.
        await GoToAsync(new DateTimeOffset(2026, 7, 15, 22, 0, 0, TimeSpan.Zero));
        Assert.Single(await UnfinishedAsync(Alice));
        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Bob, id, Guid.NewGuid(), 0));
        Assert.Equal(("Void", 0m), await InvoiceAsync(id));
        Assert.Equal("Completed", await StatusAsync(id));
        // The seller counts what comes back.
        Assert.Equal((20, 0), await StockAsync(Carrots));
        Assert.Contains(await WaitingConfirmationsAsync(), body => body.Contains("Send the goods back by 29 July 2026"));
    }

    [Fact]
    public async Task Should_NotLetTheBuyerWithdraw_From_AnExemptProduct_Or_AsABusiness()
    {
        await WithAsync<CatalogueDbContext, int>(db => db.Products.Where(product => product.Id == Carrots)
            .ExecuteUpdateAsync(set => set.SetProperty(product => product.IsFinalSale, true)));
        (Guid id, _) = await OrderTwoAsync();
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Bob, id, Guid.NewGuid(), 0, 1));
        Assert.Equal(HttpStatusCode.NoContent, await WithdrawAsync(Bob, id, Guid.NewGuid(), 1));
        Assert.False((await OrderOfAsync(Bob, id)).GetProperty("canWithdraw").GetBoolean());
        ApiEmailMessage invoice = Assert.Single(
            await SendDocumentsAsync(), email => email.Attachment!.FileName.StartsWith("invoice", StringComparison.Ordinal));
        Assert.Contains("you can't change your mind about: Carrots", invoice.Body);
        Assert.Contains("I give notice that I withdraw", invoice.Body);

        await WithAsync<OrderingDbContext, int>(db => db.Orders.ExecuteUpdateAsync(
            set => set.SetProperty(order => order.BuyerRole, CoopMarket.Api.Modules.Commerce.Data.CommerceRole.Retailer)));
        Assert.Equal(HttpStatusCode.Conflict, await WithdrawAsync(Bob, id, Guid.NewGuid(), 1));
    }

    private async Task<(Guid Id, decimal[] Lines)> OrderTwoAsync()
    {
        await StartPrivatelyAsync(Bob, Carrots, 5);
        Assert.Null(await AddAsync(Bob, Parsnips, 1));
        var checkout = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, checkout, await ReviewAsync(Bob, "Cork")));
        Guid id = Assert.Single(await PlacedAsync(Bob, checkout)).GetProperty("id").GetGuid();
        JsonElement[] lines = [.. (await OrderOfAsync(Bob, id)).GetProperty("lines").EnumerateArray()];
        Assert.Equal(["Carrots", "Parsnips"], lines.Select(line => line.GetProperty("name").GetString()));
        Assert.Equal([0, 1], lines.Select(line => line.GetProperty("position").GetInt32()));
        return (id, [.. lines.Select(line => line.GetProperty("total").GetDecimal())]);
    }

    private async Task SendAsync(Guid id)
    {
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Processing" }));
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, id, new { status = "Dispatched", expectedOn = "2026-07-02" }));
    }

    private async Task GoToAsync(DateTimeOffset time)
    {
        Clock.AdjustTime(time); // doesn't start the API's own jobs, which would do the same work at the same time
        await CheckAsync();
        await WithAsync<LatePayments, int>(async late =>
        {
            await late.CheckAsync(CancellationToken.None);
            return 0;
        });
    }

    private Task<int> CheckAsync() => WithAsync<Aftercare, int>(async aftercare =>
    {
        await aftercare.CheckAsync(CancellationToken.None);
        return 0;
    });

    private async Task<string[]> WaitingConfirmationsAsync()
    {
        await SendDocumentsAsync();
        return [.. EmailSender.Sent.Select(email => email.Body)];
    }

    private async Task<string?> StatusAsync(Guid id) => (await OrderOfAsync(Bob, id)).GetProperty("status").GetString();

    private static Task<HttpStatusCode> ConfirmAsync(HttpClient client, Guid id) =>
        StatusOfAsync(client.PostAsync($"{OrdersPath}/{id}/receipt", null));

    private static Task<HttpStatusCode> CloseAsync(HttpClient client, Guid id) =>
        StatusOfAsync(client.PostAsync($"{OrdersPath}/{id}/dispute/closing", null));

    private static Task<HttpResponseMessage> PutMessageAsync(HttpClient client, Guid id, Guid message, string text) =>
        client.PutAsJsonAsync($"{OrdersPath}/{id}/dispute/messages/{message}", new { text });

    private static Task<HttpStatusCode> WriteAsync(HttpClient client, Guid id, Guid message, string text = "Two boxes are missing") =>
        StatusOfAsync(PutMessageAsync(client, id, message, text));

    private static Task<HttpResponseMessage> PutWithdrawalAsync(HttpClient client, Guid id, Guid withdrawal, params int[] positions) =>
        client.PutAsJsonAsync($"{OrdersPath}/{id}/withdrawals/{withdrawal}", new { positions });

    private static Task<HttpStatusCode> WithdrawAsync(HttpClient client, Guid id, Guid withdrawal, params int[] positions) =>
        StatusOfAsync(PutWithdrawalAsync(client, id, withdrawal, positions));

    private async Task PutNoteAsync(Guid id, decimal amount) => Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
        Alice.PutAsJsonAsync($"{OrdersPath}/{id}/credit-notes/{Guid.NewGuid()}", new { amount, reason = "Frost" })));
}
