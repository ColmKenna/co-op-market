using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Sellers record what was paid and give credit notes. Late invoices are noticed.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PaymentTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    /// <summary>Five boxes of carrots, delivered to Cork, for a private customer.</summary>
    private const decimal Total = 73.80m;

    [Fact]
    public async Task Should_CountPartialPayments_Until_TheInvoiceIsPaid()
    {
        Guid id = await OrderAsync(Carrots, 5), first = Guid.NewGuid();
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => PayAsync(Alice, id, first, 23.80m)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(("PartlyPaid", 50m), await InvoiceAsync(id));
        Assert.Equal(50m, (await BuyerAsync()).GetProperty("owed").GetDecimal());
        // Another amount from the same form is not saved, so the seller hears about it.
        Assert.Equal(HttpStatusCode.Conflict, await PayAsync(Alice, id, first, 10m));
        Assert.Equal(["amount"], await ErrorsAsync(PutPaymentAsync(Alice, id, Guid.NewGuid(), 50.01m)));
        Assert.Equal(["amount"], await ErrorsAsync(PutPaymentAsync(Alice, id, Guid.NewGuid(), 0.001m)));
        Assert.Equal(["paidOn"], await ErrorsAsync(PutPaymentAsync(Alice, id, Guid.NewGuid(), 1m, "2099-01-01")));

        // Two payments at once can't be more than what is left.
        answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => PayAsync(Alice, id, Guid.NewGuid(), 50m)));
        Assert.Equal(1, answers.Count(answer => answer == HttpStatusCode.NoContent));
        Assert.Equal(("Paid", 0m), await InvoiceAsync(id));
        Assert.Equal(0m, (await BuyerAsync()).GetProperty("owed").GetDecimal());

        string[] titles = await TitlesAsync(Bob, id);
        Assert.Contains("Market farm received €23.80 from you. €50.00 is left to pay on INV-000001", titles);
        Assert.Contains("Market farm received €50.00 from you. INV-000001 is paid in full", titles);
        Assert.Equal(2, titles.Length);
        ApiEmailMessage[] emails = await SendDocumentsAsync();
        Assert.Single(emails, email => email.Attachment!.FileName == "payment-invoice-000001.pdf" && email.To == "bob@example.com");

        // Both sides see the payments, but only the seller sees their notes.
        JsonElement seen = (await OrderOfAsync(Bob, id)).GetProperty("payments")[0];
        Assert.Equal("T-1", seen.GetProperty("reference").GetString());
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("notes").ValueKind);
        Assert.False(seen.GetProperty("canUndo").GetBoolean());
        Assert.Equal("Mine", (await OrderOfAsync(Alice, id)).GetProperty("payments")[0].GetProperty("notes").GetString());
        Assert.DoesNotContain("Mine", await ExportAsync(await MemberIdAsync(Bob), "ordersPlaced"));
        Assert.Contains("Mine", await ExportAsync(await MemberIdAsync(Alice), "ordersReceived"));
    }

    [Fact]
    public async Task Should_LetNobodyButTheSellerChangePayments()
    {
        Guid id = await OrderAsync(Carrots, 5), payment = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await PayAsync(Alice, id, payment, 10m));
        foreach (HttpClient other in new[] { Bob, Carol })
        {
            Assert.Equal(HttpStatusCode.NotFound, await PayAsync(other, id, Guid.NewGuid(), 10m));
            Assert.Equal(HttpStatusCode.NotFound, await UndoAsync(other, id, payment));
            Assert.Equal(HttpStatusCode.NotFound, await CreditAsync(other, id, Guid.NewGuid(), 10m));
        }

        Assert.Equal(("PartlyPaid", 63.80m), await InvoiceAsync(id));
    }

    [Fact]
    public async Task Should_UndoAPaymentWithinADay_And_KeepItWithTheReason()
    {
        Guid id = await OrderAsync(Carrots, 5), payment = Guid.NewGuid();
        await PayAsync(Alice, id, payment, Total);
        Assert.Equal(["undoReason"], await ErrorsAsync(Alice.PostAsJsonAsync(
            $"{OrdersPath}/{id}/payments/{payment}/undoing", new { reason = " " })));
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(Alice, id, payment));
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(Alice, id, payment));
        Assert.Equal(("Unpaid", Total), await InvoiceAsync(id));
        JsonElement kept = (await OrderOfAsync(Bob, id)).GetProperty("payments")[0];
        Assert.Equal("Wrong buyer", kept.GetProperty("undoReason").GetString());
        // The confirmation wasn't sent yet, and now it won't be.
        Assert.DoesNotContain(await SendDocumentsAsync(), email => email.Attachment!.FileName.StartsWith("payment"));

        var second = Guid.NewGuid();
        await PayAsync(Alice, id, second, Total);
        Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Conflict, await UndoAsync(Alice, id, second));
        Assert.Equal(("Paid", 0m), await InvoiceAsync(id));
    }

    [Fact]
    public async Task Should_LowerTheInvoice_When_TheSellerGivesACreditNote()
    {
        Guid id = await OrderAsync(Carrots, 5), note = Guid.NewGuid();
        HttpStatusCode[] answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => CreditAsync(Alice, id, note, 12.30m)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal(("Unpaid", 61.50m), await InvoiceAsync(id));
        Assert.Equal(["creditAmount"], await ErrorsAsync(PutNoteAsync(Alice, id, Guid.NewGuid(), 61.51m)));
        await PayAsync(Alice, id, Guid.NewGuid(), 61.50m);
        Assert.Equal(("Paid", 0m), await InvoiceAsync(id));
        // The buyer gets money back now.
        await CreditAsync(Alice, id, Guid.NewGuid(), 61.50m);
        Assert.Equal(("Paid", -61.50m), await InvoiceAsync(id));

        ApiEmailMessage[] emails = [.. (await SendDocumentsAsync()).Where(email => email.Attachment!.FileName.StartsWith("credit-note"))];
        Assert.Equal(["credit-note-000001.pdf", "credit-note-000002.pdf"], emails.Select(email => email.Attachment!.FileName).Order());
        Assert.Equal(13.80m, await WithAsync<OrderingDbContext, decimal>(db => db.Orders.Where(order => order.Id == id)
            .SelectMany(order => order.CreditNotes).SelectMany(credit => credit.Vats).SumAsync(vat => vat.Amount)));
        foreach (HttpClient client in new[] { Alice, Bob })
        {
            using HttpResponseMessage response = await client.GetAsync($"{OrdersPath}/{id}/credit-notes/{note}");
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"{OrdersPath}/{id}/credit-notes/{note}")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Alice.GetAsync($"{OrdersPath}/{id}/credit-notes/{Guid.NewGuid()}")));
    }

    [Fact]
    public async Task Should_GiveACreditNoteForAllOfIt_When_TheOrderIsCancelled()
    {
        Guid id = await OrderAsync(Carrots, 5);
        await PayAsync(Alice, id, Guid.NewGuid(), 20m);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync(
            $"{OrdersPath}/{id}/status", new { status = "Cancelled", reason = new string('x', 500) })));
        Assert.Equal(("Void", -20m), await InvoiceAsync(id));
        JsonElement note = Assert.Single((await OrderOfAsync(Bob, id)).GetProperty("creditNotes").EnumerateArray());
        Assert.Equal(Total, note.GetProperty("total").GetDecimal());
        Assert.Equal(["amount"], await ErrorsAsync(PutPaymentAsync(Alice, id, Guid.NewGuid(), 1m)));
        Assert.Contains(await SendDocumentsAsync(), email => email.Body.Contains("You paid €20.00 more than you had to."));
    }

    [Fact]
    public async Task Should_NoticeLatePaymentsOnce_From_MidnightInIreland()
    {
        // Private customers pay on receipt, so this is due on 1 July.
        Guid id = await OrderAsync(Carrots, 5);
        await GoToAsync(new DateTimeOffset(2026, 7, 1, 22, 59, 0, TimeSpan.Zero));
        Assert.Equal(("Unpaid", Total), await InvoiceAsync(id));
        await GoToAsync(new DateTimeOffset(2026, 7, 1, 23, 0, 0, TimeSpan.Zero));
        await Task.WhenAll(CheckAsync(), CheckAsync());
        Assert.Equal(("Overdue", Total), await InvoiceAsync(id));
        Assert.Equal(["Your payment to Market farm is overdue: €73.80 for INV-000001"], await TitlesAsync(Bob, id));
        Assert.Single(await TitlesAsync(Alice, id), title => title == "Bob Byrne has yet to pay €73.80 for INV-000001, which is overdue");

        await PayAsync(Alice, id, Guid.NewGuid(), 3.80m);
        Assert.Equal(("Overdue", 70m), await InvoiceAsync(id));
        await GoToAsync(new DateTimeOffset(2026, 7, 8, 11, 0, 0, TimeSpan.Zero));
        await CheckAsync();
        Assert.Single(await TitlesAsync(Alice, id), title => title.Contains("Consider putting this buyer on hold"));
        Assert.DoesNotContain(await TitlesAsync(Bob, id), title => title.Contains("on hold"));

        await GoToAsync(new DateTimeOffset(2026, 7, 30, 11, 0, 0, TimeSpan.Zero));
        Assert.False((await BuyerAsync()).GetProperty("isAtRisk").GetBoolean());
        await GoToAsync(new DateTimeOffset(2026, 7, 31, 11, 0, 0, TimeSpan.Zero));
        Assert.True((await BuyerAsync()).GetProperty("isAtRisk").GetBoolean());

        // Another invoice that is only just late keeps the mark, until that is paid too.
        Guid second = await OrderAsync(Parsnips, 1);
        await GoToAsync(new DateTimeOffset(2026, 8, 1, 11, 0, 0, TimeSpan.Zero));
        await PayAsync(Alice, id, Guid.NewGuid(), 70m);
        Assert.True((await BuyerAsync()).GetProperty("isAtRisk").GetBoolean());
        await CreditAsync(Alice, second, Guid.NewGuid(), (await InvoiceAsync(second)).Balance);
        Assert.Equal(("Void", 0m), await InvoiceAsync(second));
        Assert.False((await BuyerAsync()).GetProperty("isAtRisk").GetBoolean());
        Assert.Empty(await UnfinishedInvoicesAsync());

        JsonElement counts = (await Alice.GetFromJsonAsync<JsonElement>($"{OrdersPath}?received=true&invoice=Overdue"))
            .GetProperty("invoiceCounts");
        Assert.Equal(
            ["Unpaid 0", "Void 1", "PartlyPaid 0", "Paid 1", "Overdue 0"],
            counts.EnumerateArray().Select(count => $"{count.GetProperty("status").GetString()} {count.GetProperty("count").GetInt32()}"));
    }

    private Task<Guid[]> UnfinishedInvoicesAsync() => WithAsync<OrderingDbContext, Guid[]>(
        db => db.Invoices.Where(Invoice.IsStillOpen).Select(invoice => invoice.OrderId).ToArrayAsync());

    private async Task GoToAsync(DateTimeOffset time)
    {
        Clock.Advance(time - Clock.GetUtcNow());
        await CheckAsync();
    }

    private Task<int> CheckAsync() => WithAsync<LatePayments, int>(async late =>
    {
        await late.CheckAsync(CancellationToken.None);
        return 0;
    });

    private async Task<ApiEmailMessage[]> SendDocumentsAsync()
    {
        await WithAsync<DocumentMailer, int>(async mailer =>
        {
            await mailer.SendWaitingAsync(CancellationToken.None);
            return 0;
        });
        return [.. EmailSender.Sent.Where(email => email.Attachment is not null)];
    }

    /// <returns>What the alerts about this order say, without the first one about the order itself.</returns>
    private async Task<string[]> TitlesAsync(HttpClient client, Guid order)
    {
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<OrderingDbContext>, int>(async sender =>
        {
            await sender.DeliverAsync(CancellationToken.None);
            return 0;
        });
        return
        [
            .. (await AlertsAsync(client))
                .Where(alert => alert.GetProperty("subjectId").GetGuid() == order && alert.GetProperty("kind").GetString() != "OrderReceived")
                .Select(alert => alert.GetProperty("title").GetString()!)
        ];
    }

    private static Task<JsonElement> OrderOfAsync(HttpClient client, Guid id) =>
        client.GetFromJsonAsync<JsonElement>($"{OrdersPath}/{id}");

    private async Task<(string? Status, decimal Balance)> InvoiceAsync(Guid id)
    {
        JsonElement invoice = (await OrderOfAsync(Alice, id)).GetProperty("invoice");
        return (invoice.GetProperty("status").GetString(), invoice.GetProperty("balance").GetDecimal());
    }

    private async Task<JsonElement> BuyerAsync() =>
        (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/credit")).GetProperty("buyers")[0];

    private static Task<HttpResponseMessage> PutPaymentAsync(
        HttpClient client, Guid order, Guid payment, decimal amount, string paidOn = "2026-07-01") =>
        client.PutAsJsonAsync(
            $"{OrdersPath}/{order}/payments/{payment}",
            new { amount, paidOn, method = "BankTransfer", reference = " T-1 ", notes = "Mine" });

    private static Task<HttpStatusCode> PayAsync(HttpClient client, Guid order, Guid payment, decimal amount) =>
        StatusOfAsync(PutPaymentAsync(client, order, payment, amount));

    private static Task<HttpStatusCode> UndoAsync(HttpClient client, Guid order, Guid payment) => StatusOfAsync(
        client.PostAsJsonAsync($"{OrdersPath}/{order}/payments/{payment}/undoing", new { reason = "Wrong buyer" }));

    private static Task<HttpResponseMessage> PutNoteAsync(HttpClient client, Guid order, Guid note, decimal amount) =>
        client.PutAsJsonAsync($"{OrdersPath}/{order}/credit-notes/{note}", new { amount, reason = "Two boxes were damaged" });

    private static Task<HttpStatusCode> CreditAsync(HttpClient client, Guid order, Guid note, decimal amount) =>
        StatusOfAsync(PutNoteAsync(client, order, note, amount));
}
