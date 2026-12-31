using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>A cart becomes one order and one invoice for each seller, all of them or none.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class CheckoutTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    [Fact]
    public async Task Should_LoadInvoiceDetailsOnceForFiftyQueuedDocuments()
    {
        Guid order = await OrderAsync(Carrots, 5);
        await WithAsync<OrderingDbContext, int>(async db =>
        {
            // The checkout already queued the first copy.
            for (int i = 1; i < 50; i++)
                db.DocumentEmails.Add(new DocumentEmail
                {
                    Id = Guid.NewGuid(), OrderId = order, Kind = DocumentKind.Invoice, DueAtUtc = Clock.GetUtcNow()
                });
            return await db.SaveChangesAsync();
        });

        using var commands = new SqlCommandCounter(currentFlowOnly: true);
        ApiEmailMessage[] sent = await SendDocumentsAsync();

        Assert.Equal(50, sent.Length);
        Assert.All(sent, message => Assert.Equal("bob@example.com", message.To));
        Assert.Single(commands.Commands, sql => sql.Contains("[OrderLines]"));
        Assert.Single(commands.Commands, sql => sql.Contains("[OrderVats]"));
        Assert.DoesNotContain(commands.Commands, sql =>
            sql.Contains("[CreditNotes]") || sql.Contains("[Payments]") || sql.Contains("[Withdrawals]"));
    }

    [Fact]
    public async Task Should_PlaceOneOrderWithEachSeller()
    {
        Assert.Null(await AddAsync(Bob, Carrots, 10));
        Assert.Null(await AddAsync(Bob, Bread, 2));
        await OpenBusinessAsync(Bob, "Bob's shop");

        JsonElement review = await ReviewAsync(Bob, "Cork");
        // €70 and €16.10 VAT, with €12.30 for delivery, and €20 and €4.60 VAT with €5.
        Assert.Equal(98.40m + 29.60m, review.GetProperty("total").GetDecimal());
        JsonElement farm = review.GetProperty("sellers")[0];
        Assert.Equal("2026-07-31", farm.GetProperty("dueOn").GetString());
        Assert.Equal(80m, farm.GetProperty("totals").GetProperty("net").GetDecimal());
        Assert.Equal(18.40m, farm.GetProperty("totals").GetProperty("vat").GetDecimal());

        var checkout = Guid.NewGuid();
        using (var commands = new SqlCommandCounter())
        {
            Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, checkout, review, reference: " PO 7 ", wishedOn: "2026-07-09"));
            Assert.Single(commands.Commands, sql => sql.Contains("UPDLOCK, HOLDLOCK") && sql.Contains("SellerLedgers"));
            Assert.Single(commands.Commands, sql => sql.Contains("UPDLOCK, ROWLOCK") && sql.Contains("[Products]"));
            Assert.Single(commands.Commands, sql => sql.Contains("sp_sequence_get_range"));
        }
        Assert.Equal(0, await CountAsync(Bob));
        JsonElement[] placed = await PlacedAsync(Bob, checkout);
        Assert.Equal(["Market farm", "Village bakery"], placed.Select(order => order.GetProperty("otherName").GetString()));
        Assert.Equal(placed[0].GetProperty("number").GetInt64() + 1, placed[1].GetProperty("number").GetInt64());
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Alice.GetAsync($"{OrdersPath}/checkouts/{checkout}")));

        string path = $"{OrdersPath}/{placed[0].GetProperty("id").GetGuid()}";
        JsonElement bought = await Bob.GetFromJsonAsync<JsonElement>(path), sold = await Alice.GetFromJsonAsync<JsonElement>(path);
        Assert.True(bought.GetProperty("isYours").GetBoolean());
        Assert.False(sold.GetProperty("isYours").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync(path)));
        Assert.Equal("PO 7", sold.GetProperty("reference").GetString());
        Assert.Equal("2026-07-09", sold.GetProperty("wishedOn").GetString());
        Assert.Equal("Bob's shop", sold.GetProperty("buyer").GetProperty("name").GetString());
        Assert.Equal("IE1234567T", sold.GetProperty("buyer").GetProperty("vatNumber").GetString());
        Assert.Equal("Patrick Street", sold.GetProperty("deliverTo").GetProperty("line1").GetString());
        Assert.Equal(1, sold.GetProperty("invoice").GetProperty("number").GetInt32());
        Assert.Equal("Unpaid", sold.GetProperty("invoice").GetProperty("status").GetString());
        Assert.Equal(7m, Assert.Single(sold.GetProperty("lines").EnumerateArray()).GetProperty("unitPrice").GetDecimal());

        Assert.Equal(10, await ReservedAsync(Carrots));
        Assert.Equal(2, await ReservedAsync(Bread));
        JsonElement[] alerts = await WaitForAlertsAsync(Alice, "alerts");
        Assert.Contains(alerts, alert => alert.GetProperty("kind").GetString() == "OrderReceived" &&
                                         alert.GetProperty("subjectId").GetGuid() == placed[0].GetProperty("id").GetGuid());
        // Only 1 loaf is left, which is below the threshold of 10 from the start, so there is nothing new to say.
        Assert.DoesNotContain(await WaitForAlertsAsync(Carol, "alerts"), alert => alert.GetProperty("kind").GetString() == "LowStock");

        JsonElement buyer = (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/credit")).GetProperty("buyers")[0];
        Assert.Equal(98.40m, buyer.GetProperty("owed").GetDecimal());
        Assert.Equal(1, buyer.GetProperty("unpaidInvoices").GetInt32());
        Assert.Equal("2026-07-01", buyer.GetProperty("oldestUnpaidOn").GetString());
    }

    [Fact]
    public async Task Should_PlaceOnce_When_ThePageIsSentTwice()
    {
        await StartPrivatelyAsync(Bob, Carrots, 5);
        JsonElement review = await ReviewAsync(Bob, "Cork");
        // Private customers pay what they saw: 5 × €12.30, and €12.30 for delivery.
        Assert.Equal(73.80m, review.GetProperty("total").GetDecimal());
        Assert.Equal("2026-07-01", review.GetProperty("sellers")[0].GetProperty("dueOn").GetString());
        var checkout = Guid.NewGuid();
        HttpStatusCode[] answers = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => PlaceAsync(Bob, checkout, review)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        JsonElement order = Assert.Single(await PlacedAsync(Bob, checkout));
        Assert.Equal(73.80m, order.GetProperty("total").GetDecimal());
        Assert.Equal(5, await ReservedAsync(Carrots));
        Assert.Equal("1", await InvoiceNumbersAsync(Farm));
    }

    [Fact]
    public async Task Should_SellTheLastOneOnce_When_TwoBuyersOrderAtTheSameTime()
    {
        await ChangeProductAsync(Carrots, product => product.Available = 5);
        await ChooseRolesAsync(Carol, "Retailer", "Customer");
        await StartPrivatelyAsync(Bob, Carrots, 5);
        await StartPrivatelyAsync(Carol, Carrots, 5);
        JsonElement bob = await ReviewAsync(Bob, "Cork"), carol = await ReviewAsync(Carol, "Cork");
        HttpStatusCode[] answers = await Task.WhenAll(
            PlaceAsync(Bob, Guid.NewGuid(), bob), PlaceAsync(Carol, Guid.NewGuid(), carol));
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Order());
        Assert.Equal(5, await ReservedAsync(Carrots));
        Assert.Equal("1", await InvoiceNumbersAsync(Farm));
    }

    [Fact]
    public async Task Should_KeepInvoiceNumbersWithoutGaps_When_ManyOrderAtTheSameTime()
    {
        await ChooseRolesAsync(Carol, "Retailer", "Customer");
        // They add the same two sellers in a different order.
        await StartPrivatelyAsync(Bob, Parsnips, 1);
        await SellBreadByAsync();
        Assert.Null(await AddAsync(Bob, Bread, 1));
        SwitchTo(Carol, "Customer");
        Assert.Null(await AddAsync(Carol, Parsnips, 1));
        SwitchTo(Alice, "Customer");
        Assert.Null(await AddAsync(Alice, Bread, 1));
        JsonElement[] reviews = await Task.WhenAll(ReviewAsync(Bob, "Cork"), ReviewAsync(Carol, "Cork"), ReviewAsync(Alice, "Cork"));
        HttpStatusCode[] answers = await Task.WhenAll(
            PlaceAsync(Bob, Guid.NewGuid(), reviews[0]), PlaceAsync(Carol, Guid.NewGuid(), reviews[1]),
            PlaceAsync(Alice, Guid.NewGuid(), reviews[2]));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer));
        Assert.Equal("1, 2", await InvoiceNumbersAsync(Farm));
        Assert.Equal("1, 2", await InvoiceNumbersAsync(Bakery));

        Task<int> SellBreadByAsync() => ChangeProductAsync(Bread, product => product.Available = 30);
    }

    [Fact]
    public async Task Should_PlaceNothing_When_OneProductIsShort_And_OfferARepairedCart()
    {
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Carrots, 10));
        Assert.Null(await AddAsync(Bob, Parsnips, 2));
        Assert.Null(await AddAsync(Bob, Bread, 3));
        JsonElement review = await ReviewAsync(Bob, "Cork");
        await ChangeProductAsync(Bread, product => product.Available = 2);
        await ChangeProductAsync(Parsnips, product => product.State = ProductState.Paused);
        Assert.Equal(HttpStatusCode.Conflict, await PlaceAsync(Bob, Guid.NewGuid(), review));
        Assert.Equal(0, await WithAsync<OrderingDbContext, int>(db => db.Orders.CountAsync()));
        Assert.Equal(0, await ReservedAsync(Carrots));
        Assert.Equal(3, await CountAsync(Bob));

        review = await ReviewAsync(Bob, "Cork");
        Assert.Equal(JsonValueKind.Null, review.GetProperty("fingerprint").ValueKind);
        Assert.Equal("Lines, Lines", Problems(review));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Bob.PostAsync($"{Path}/repair", null)));
        Assert.Equal(2, Line(await CartAsync(Bob), Bread).GetProperty("quantity").GetInt32());
        Assert.Equal(2, await CountAsync(Bob));
        review = await ReviewAsync(Bob, "Cork");
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, Guid.NewGuid(), review));
    }

    [Fact]
    public async Task Should_AskAgain_When_AnythingChangedThatTheBuyerPaysFor()
    {
        await StartPrivatelyAsync(Bob, Carrots, 5);
        JsonElement review = await ReviewAsync(Bob, "Cork");
        Assert.Equal(HttpStatusCode.Conflict, await PlaceAsync(Bob, Guid.NewGuid(), review, county: "Kerry"));
        await ChangeProductAsync(Carrots, product => product.UnitPrice = 9.99m);
        Assert.Equal(HttpStatusCode.Conflict, await PlaceAsync(Bob, Guid.NewGuid(), review));
        review = await ReviewAsync(Bob, "Cork");
        await DeliverAsync(Farm, collection: false, ("Cork", 12.31m));
        Assert.Equal(HttpStatusCode.Conflict, await PlaceAsync(Bob, Guid.NewGuid(), review));
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, Guid.NewGuid(), await ReviewAsync(Bob, "Cork")));
    }

    [Fact]
    public async Task Should_StopAtTheCreditLimit_AlsoWithTwoOrdersAtOnce()
    {
        await OpenBusinessAsync(Bob, "Bob's shop");
        await SetCreditAsync(limit: 150);
        Assert.Null(await AddAsync(Bob, Parsnips, 5));
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Parsnips, 5));
        JsonElement personal = await ReviewAsync(Bob, "Cork");
        SwitchTo(Bob, "Retailer");
        JsonElement business = await ReviewAsync(Bob, "Cork");
        // Each costs €73.80, so both fit, but not after €10 less.
        await SetCreditAsync(limit: 140);
        using HttpClient other = await SignInAsync("bob", "Bobby");
        SwitchTo(other, "Customer");
        HttpStatusCode[] answers = await Task.WhenAll(
            PlaceAsync(Bob, Guid.NewGuid(), business), PlaceAsync(other, Guid.NewGuid(), personal));
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Order());
        SwitchTo(Bob, answers[0] == HttpStatusCode.Conflict ? "Retailer" : "Customer");
        JsonElement review = await ReviewAsync(Bob, "Cork");
        Assert.Equal("OverCreditLimit", Problems(review));
        Assert.Equal(66.20m, review.GetProperty("sellers")[0].GetProperty("creditLeft").GetDecimal());

        Guid bob = await MemberIdAsync(Bob);
        await StatusOfAsync(Alice.PutAsJsonAsync(
            $"/api/v1/credit/buyers/{bob}", new { term = (string?)null, limitChoice = "Unlimited", status = "OnHold" }));
        review = await ReviewAsync(Bob, "Cork");
        Assert.Equal("OnHold", Problems(review));
        Assert.Equal(HttpStatusCode.Conflict, await PlaceAsync(Bob, Guid.NewGuid(), review));
    }

    [Fact]
    public async Task Should_DeliverOrLetCollect_AsTheSellerDoes()
    {
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Bread, 1));
        Assert.Equal("CountyNeeded", Problems(await ReviewAsync(Bob, null)));
        Assert.Equal("NoDelivery", Problems(await ReviewAsync(Bob, "Mayo")));
        JsonElement review = await ReviewAsync(Bob, null, Bakery);
        Assert.Equal(12.30m, review.GetProperty("total").GetDecimal());

        // Nobody needs an address to collect something.
        var checkout = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync(Checkout, new
        {
            checkoutId = checkout, fingerprint = review.GetProperty("fingerprint").GetString(), collectFrom = new[] { Bakery },
            contact = new { name = "Bob Byrne", phone = "021 123 4567" }, saveContact = true
        })));
        JsonElement order = await Carol.GetFromJsonAsync<JsonElement>(
            $"{OrdersPath}/{(await PlacedAsync(Bob, checkout))[0].GetProperty("id").GetGuid()}");
        Assert.Equal(JsonValueKind.Null, order.GetProperty("deliverTo").ValueKind);
        Assert.Equal("Bob Byrne", order.GetProperty("buyer").GetProperty("name").GetString());
        JsonElement saved = (await Bob.GetFromJsonAsync<JsonElement>($"{Checkout}/contact")).GetProperty("contact");
        Assert.Equal("021 123 4567", saved.GetProperty("phone").GetString());

        // The farm has no collection, so asking for it doesn't make delivery free.
        Assert.Null(await AddAsync(Bob, Parsnips, 1));
        Assert.Equal(24.60m, (await ReviewAsync(Bob, "Cork", Farm)).GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Should_AskForDeliveryAddressBeforeTreatingAChangedQuoteAsAConflict()
    {
        await StartPrivatelyAsync(Bob, Parsnips, 1);
        using var response = await Bob.PostAsJsonAsync(Checkout, new
        {
            checkoutId = Guid.NewGuid(), contact = new { name = "Bob", phone = "021 123 4567" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Equal(["county", "line1", "town"], errors.EnumerateObject().Select(error => error.Name).Order());
        Assert.Equal(0, await ReservedAsync(Parsnips));
    }

    [Fact]
    public async Task Should_SayWhatToCorrect()
    {
        await StartPrivatelyAsync(Bob, Parsnips, 1);
        using HttpResponseMessage response = await Bob.PostAsJsonAsync(Checkout, new
        {
            checkoutId = Guid.NewGuid(), contact = new { name = " ", phone = "12", county = "Paris" }, wishedOn = "2026-06-30",
            reference = new string('x', 61)
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            ["county", "line1", "name", "phone", "reference", "town", "wishedOn"],
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateObject()
            .Select(error => error.Name).Order());
    }

    [Fact]
    public async Task Should_NeedAPhoneNumberToSellToPrivateCustomers_And_AProfileToBuyAsABusiness()
    {
        await StartPrivatelyAsync(Bob, Parsnips, 1);
        await OpenBusinessAsync(Alice, "Market farm", phone: null);
        Assert.Equal("NotForPrivateCustomers", Problems(await ReviewAsync(Bob, "Cork")));
        Assert.Contains("private customers", await AddAsync(Bob, Carrots, 5));

        SwitchTo(Bob, "Retailer");
        Assert.Null(await AddAsync(Bob, Parsnips, 1));
        JsonElement review = await ReviewAsync(Bob, "Cork");
        Assert.True(review.GetProperty("needsBusinessProfile").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await PlaceAsync(Bob, Guid.NewGuid(), review));
        await OpenBusinessAsync(Bob, "Bob's shop");
        JsonElement contact = (await Bob.GetFromJsonAsync<JsonElement>($"{Checkout}/contact")).GetProperty("contact");
        var combined = await Bob.GetFromJsonAsync<JsonElement>($"{Checkout}/contact?includeReview=true");
        Assert.Equal(contact.GetRawText(), combined.GetProperty("contact").GetRawText());
        var expected = await ReviewAsync(Bob, "Cork");
        Assert.Equal(expected.GetProperty("fingerprint").GetString(), combined.GetProperty("review").GetProperty("fingerprint").GetString());
        Assert.Equal("Cobh", contact.GetProperty("town").GetString());
        Assert.Equal("Cork", contact.GetProperty("county").GetString());
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, Guid.NewGuid(), await ReviewAsync(Bob, "Cork")));
    }

    [Fact]
    public async Task Should_EmailTheInvoiceToTheBuyer_And_LetBothDownloadIt()
    {
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync("/api/v1/credit", new
        {
            businessTerm = "Net30", privateTerm = "Net7", paymentInstructions = " IBAN IE29\r\nMarket farm "
        })));
        await StartPrivatelyAsync(Bob, Parsnips, 1);
        var checkout = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, checkout, await ReviewAsync(Bob, "Cork")));
        Guid id = (await PlacedAsync(Bob, checkout))[0].GetProperty("id").GetGuid();
        // What the seller changes later doesn't change this invoice.
        await StatusOfAsync(Alice.PutAsJsonAsync("/api/v1/credit", new { businessTerm = "Net30", privateTerm = "Net7" }));
        JsonElement order = await Bob.GetFromJsonAsync<JsonElement>($"{OrdersPath}/{id}");
        Assert.Equal("IBAN IE29\nMarket farm", order.GetProperty("invoice").GetProperty("paymentInstructions").GetString());

        EmailSender.IsFailing = true;
        await SendInvoicesAsync();
        EmailSender.IsFailing = false;
        await SendInvoicesAsync();
        Assert.DoesNotContain(EmailSender.Sent, email => email.Attachment is not null);
        // Changing the time like this doesn't start the API's own job, so only the two calls here can send it.
        Clock.AdjustTime(Clock.GetUtcNow().AddMinutes(5));
        await Task.WhenAll(SendInvoicesAsync(), SendInvoicesAsync());
        Assert.Equal(0, await WaitingInvoicesAsync());
        Clock.AdjustTime(Clock.GetUtcNow().AddDays(1));
        await SendInvoicesAsync();
        ApiEmailMessage email = Assert.Single(EmailSender.Sent, email => email.Attachment is not null);
        Assert.Equal("bob@example.com", email.To);
        Assert.Contains("IBAN IE29", email.Body);
        string fileName = $"invoice-000001-order-{order.GetProperty("number").GetInt64()}.pdf";
        Assert.Equal(fileName, email.Attachment!.FileName);

        foreach (HttpClient client in new[] { Alice, Bob })
        {
            using HttpResponseMessage response = await client.GetAsync($"{OrdersPath}/{id}/invoice");
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(fileName, response.Content.Headers.ContentDisposition?.FileName);
            Assert.True((await response.Content.ReadAsByteArrayAsync()).AsSpan().StartsWith("%PDF"u8));
        }

        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"{OrdersPath}/{id}/invoice")));

        Task SendInvoicesAsync() => WithAsync<DocumentMailer, int>(async mailer =>
        {
            await mailer.SendWaitingAsync(CancellationToken.None);
            return 0;
        });

        Task<int> WaitingInvoicesAsync() => WithAsync<OrderingDbContext, int>(db => db.DocumentEmails.CountAsync());
    }

    [Fact]
    public async Task Should_NotEmailAnInvoiceAgain_When_TheApiStopsHalfway()
    {
        await OrderAsync(Carrots, 5);
        await OrderAsync(Carrots, 5);
        using var stop = new CancellationTokenSource();
        EmailSender.WhileSending = stop.CancelAsync;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendDocumentsAsync(stop.Token));
        EmailSender.WhileSending = null;
        Clock.AdjustTime(Clock.GetUtcNow().AddDays(1));
        ApiEmailMessage[] sent = await SendDocumentsAsync();

        Assert.Equal(["invoice-000001", "invoice-000002"], InvoicesIn(sent));
    }

    [Fact]
    public async Task Should_KeepAnInvoiceFromOtherCopiesOfTheApi_When_TheEmailsBeforeItTookLong()
    {
        await OrderAsync(Carrots, 5);
        await OrderAsync(Carrots, 5);
        EmailSender.WhileSending = () =>
        {
            Clock.AdjustTime(Clock.GetUtcNow().AddMinutes(10));
            EmailSender.WhileSending = () =>
            {
                EmailSender.WhileSending = null;
                return SendDocumentsAsync(); // another copy, while the second email is on its way
            };
            return Task.CompletedTask;
        };

        ApiEmailMessage[] sent = await SendDocumentsAsync();

        Assert.Equal(["invoice-000001", "invoice-000002"], InvoicesIn(sent));
    }

    /// <returns>The start of each file name, without the number of the order.</returns>
    private static string[] InvoicesIn(ApiEmailMessage[] sent) =>
        [.. sent.Select(email => email.Attachment!.FileName.Split("-order-")[0]).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Should_WarnTheSeller_When_AnOrderLeavesLittle()
    {
        await StartPrivatelyAsync(Bob, Carrots, 15);
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(Bob, Guid.NewGuid(), await ReviewAsync(Bob, "Cork")));
        await WaitForAsync(async () =>
            (await AlertsAsync(Alice)).Any(alert => alert.GetProperty("kind").GetString() == "LowStock"));
    }

    [Fact]
    public async Task Should_KeepOrdersForSixYears_When_AMemberLeaves()
    {
        await StartPrivatelyAsync(Bob, Parsnips, 1);
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(
            Bob, Guid.NewGuid(), await ReviewAsync(Bob, "Cork"), saveContact: true));
        Guid bob = await MemberIdAsync(Bob), alice = await MemberIdAsync(Alice);
        foreach (Guid member in new[] { bob, alice })
        {
            Assert.True(await WithAsync<IOrderingDirectory, bool>(
                ordering => ordering.HasUnfinishedAsync(member, CancellationToken.None)));
        }

        Assert.Single(await UnfinishedAsync(Bob));
        Assert.Single(await UnfinishedAsync(Alice));
        Assert.Empty(await UnfinishedAsync(Carol));
        Assert.Contains("Patrick Street", await ExportAsync(bob, "ordersPlaced"));
        Assert.Contains("Patrick Street", await ExportAsync(bob, "savedAddresses"));
        Assert.Contains("Bob Byrne", await ExportAsync(alice, "ordersReceived"));
        Assert.Equal("[]", await ExportAsync(alice, "ordersPlaced"));

        await WithAsync<IOrderingDirectory, int>(async ordering =>
        {
            await ordering.EraseAsync(bob, CancellationToken.None);
            return 0;
        });
        Assert.Equal(0, await WithAsync<OrderingDbContext, int>(db => db.SavedAddresses.CountAsync()));
        Assert.Equal(1, await ForgetAsync());
        Clock.Advance(TimeSpan.FromDays((365 * 6) + 3));
        Assert.Equal(0, await ForgetAsync());
        Assert.Equal(0, await WithAsync<OrderingDbContext, int>(db => db.Invoices.CountAsync()));

        Task<int> ForgetAsync() => WithAsync<OrderingDbContext, int>(async db =>
        {
            await WithAsync<Orders, int>(async orders =>
            {
                await orders.ForgetAsync(CancellationToken.None);
                return 0;
            });
            return await db.Orders.CountAsync();
        });
    }
}
