using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>The farm and the bakery deliver, so that Bob can order from them.</summary>
public abstract class OrderTests(SqlServerFixture sqlServer) : MarketTests(sqlServer)
{
    protected const string Checkout = "/api/v1/checkout";
    protected const string OrdersPath = "/api/v1/orders";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await DeliverAsync(Farm, collection: false, ("Cork", 12.30m), ("Kerry", 20m));
        await DeliverAsync(Bakery, collection: true, ("Cork", 5m));
    }

    protected Task<int> DeliverAsync(Guid business, bool collection, params (string County, decimal Amount)[] fees) =>
        WithAsync<CatalogueDbContext, int>(async db =>
        {
            await db.DeliverySettings.Where(settings => settings.BusinessId == business).ExecuteDeleteAsync();
            var settings = new DeliverySettings { BusinessId = business, Version = Guid.NewGuid(), Collection = collection };
            settings.Fees.AddRange(fees.Select(fee => new DeliveryFee { BusinessId = business, County = fee.County, Amount = fee.Amount }));
            db.DeliverySettings.Add(settings);
            return await db.SaveChangesAsync();
        });

    protected static async Task StartPrivatelyAsync(HttpClient client, Guid product, int quantity)
    {
        SwitchTo(client, "Customer");
        Assert.Null(await AddAsync(client, product, quantity));
    }

    protected static async Task<JsonElement> ReviewAsync(HttpClient client, string? county, params Guid[] collectFrom)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync($"{Checkout}/review", new { county, collectFrom });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    protected static Task<HttpStatusCode> PlaceAsync(
        HttpClient client, Guid checkoutId, JsonElement review, string county = "Cork", string? reference = null,
        string? wishedOn = null, bool saveContact = false,
        Guid[]? collectFrom = null) =>
        StatusOfAsync(client.PostAsJsonAsync(Checkout, new
        {
            checkoutId, fingerprint = review.GetProperty("fingerprint").GetString(), reference, wishedOn, saveContact, collectFrom,
            contact = new
            {
                name = "Bob Byrne", phone = "021 123 4567", line1 = "Patrick Street", town = "Cork", county, postcode = "t12 x70a"
            }
        }));

    protected static async Task<JsonElement[]> PlacedAsync(HttpClient client, Guid checkout) =>
        (await client.GetFromJsonAsync<JsonElement[]>($"{OrdersPath}/checkouts/{checkout}"))!;

    protected static async Task<JsonElement[]> UnfinishedAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>($"{OrdersPath}/unfinished"))!;

    protected static string Problems(JsonElement review) => string.Join(
        ", ", review.GetProperty("sellers").EnumerateArray().Select(seller => seller.GetProperty("problem").GetString()));

    protected Task<int> ReservedAsync(Guid product) => WithAsync<CatalogueDbContext, int>(
        db => db.Products.Where(existing => existing.Id == product).Select(existing => existing.Reserved).SingleAsync());

    protected async Task<string> InvoiceNumbersAsync(Guid business) => string.Join(", ", await WithAsync<OrderingDbContext, int[]>(
        db => db.Invoices.Where(invoice => invoice.BusinessId == business).Select(invoice => invoice.Number).Order().ToArrayAsync()));

    protected async Task SetCreditAsync(decimal limit)
    {
        using HttpResponseMessage response = await Alice.PutAsJsonAsync(
            "/api/v1/credit", new { businessTerm = "Net30", privateTerm = "DueOnReceipt", creditLimit = limit });
        response.EnsureSuccessStatusCode();
    }

    protected Task<string> ExportAsync(Guid member, string key) => ExportAsync<OrderingData>(member, key);

    private protected async Task<string> ExportAsync<TSource>(Guid member, string key) where TSource : IMemberDataSource
    {
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        TSource data = scope.ServiceProvider.GetServices<IMemberDataSource>().OfType<TSource>().Single();
        var exported = new ExportedMember(member, "x");
        PendingExportSections pending = await data.CollectAsync(exported, CancellationToken.None);
        ExportedNames names = await scope.ServiceProvider.GetRequiredService<IMemberDirectory>()
            .FindExportedNamesAsync(exported, pending.MemberIds, CancellationToken.None);
        return JsonSerializer.Serialize(pending.Build(names).Single(section => section.Key == key).Content);
    }

    /// <returns>The order that Bob placed as a private customer.</returns>
    protected async Task<Guid> OrderAsync(Guid product, int quantity, params Guid[] collectFrom)
    {
        await StartPrivatelyAsync(Bob, product, quantity);
        var checkout = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, await PlaceAsync(
            Bob, checkout, await ReviewAsync(Bob, "Cork", collectFrom), collectFrom: collectFrom));
        return (await PlacedAsync(Bob, checkout))[0].GetProperty("id").GetGuid();
    }

    private protected async Task<ApiEmailMessage[]> SendDocumentsAsync(CancellationToken token = default)
    {
        await WithAsync<DocumentMailer, int>(async mailer =>
        {
            await mailer.SendWaitingAsync(token);
            return 0;
        });
        return [.. EmailSender.Sent.Where(email => email.Attachment is not null)];
    }

    /// <returns>What the alerts about this order say, without the first one about the order itself.</returns>
    protected async Task<string[]> TitlesAsync(HttpClient client, Guid order)
    {
        await WithAsync<AlertSender<OrderingDbContext>, int>(async sender =>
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

    protected static Task<JsonElement> OrderOfAsync(HttpClient client, Guid id) =>
        client.GetFromJsonAsync<JsonElement>($"{OrdersPath}/{id}");

    protected async Task<(string? Status, decimal Balance)> InvoiceAsync(Guid id)
    {
        JsonElement invoice = (await OrderOfAsync(Alice, id)).GetProperty("invoice");
        return (invoice.GetProperty("status").GetString(), invoice.GetProperty("balance").GetDecimal());
    }

    protected static Task<HttpStatusCode> MoveAsync(HttpClient client, Guid id, object input) =>
        StatusOfAsync(client.PutAsJsonAsync($"{OrdersPath}/{id}/status", input));


    protected Task<(int Available, int Reserved)> StockAsync(Guid product) => WithAsync<CatalogueDbContext, (int, int)>(async db =>
    {
        Product found = await db.Products.SingleAsync(existing => existing.Id == product);
        return (found.Available, found.Reserved);
    });
}
