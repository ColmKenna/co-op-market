using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Sellers set payment terms and credit limits, for everyone and for one buyer.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class CreditTests(SqlServerFixture sqlServer) : MarketTests(sqlServer)
{
    private const string Credit = "/api/v1/credit";

    [Fact]
    public async Task Should_UseTheDefaults_Then_WhatTheSellerSet_Then_WhatIsSetForTheBuyer()
    {
        JsonElement settings = await Alice.GetFromJsonAsync<JsonElement>(Credit);
        Assert.Equal("Net30", settings.GetProperty("businessTerm").GetString());
        Assert.Equal("DueOnReceipt", settings.GetProperty("privateTerm").GetString());
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("creditLimit").ValueKind);
        Assert.Empty(settings.GetProperty("buyers").EnumerateArray());

        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Equal("Net30", await TermAsync());
        SwitchTo(Bob, "Customer");
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Assert.Equal("DueOnReceipt", await TermAsync());

        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(Alice, "Net60", "Net14", 100));
        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(Alice, "Net60", "Net14", 250.55m));
        Assert.Equal("Net14", await TermAsync());
        SwitchTo(Bob, "Retailer");
        Assert.Equal("Net60", await TermAsync());

        Guid bob = await TradeAsync();
        Assert.Equal(HttpStatusCode.NoContent, await SaveBuyerAsync(Alice, bob, "Net7", "Own", 40));
        Assert.Equal("Net7", await TermAsync());
        settings = await Alice.GetFromJsonAsync<JsonElement>(Credit);
        Assert.Equal(250.55m, settings.GetProperty("creditLimit").GetDecimal());
        JsonElement buyer = Assert.Single(settings.GetProperty("buyers").EnumerateArray());
        Assert.Equal("Bobby", buyer.GetProperty("name").GetString());
        Assert.Equal(40m, buyer.GetProperty("creditLimit").GetDecimal());

        // An amount only counts together with the choice for it.
        Assert.Equal(HttpStatusCode.NoContent, await SaveBuyerAsync(Alice, bob, null, "Unlimited", 40));
        buyer = await Alice.GetFromJsonAsync<JsonElement>($"{Credit}/buyers/{bob}");
        Assert.Equal(JsonValueKind.Null, buyer.GetProperty("creditLimit").ValueKind);
        Assert.Equal("Net60", await TermAsync());
    }

    [Theory]
    [InlineData("Standard", 100)]
    [InlineData("Unlimited", null)]
    [InlineData("Own", 20)]
    public void Should_ResolveTheLimit(string name, int? expected)
    {
        LimitChoice choice = Enum.Parse<LimitChoice>(name);
        var account = new BuyerAccount { LimitChoice = choice, CreditLimit = choice == LimitChoice.Own ? 20 : null };
        TradeTerms terms = BuyerAccounts.Resolve(
            new CreditSettings { CreditLimit = 100 }, account, Api.Modules.Commerce.Data.CommerceRole.Retailer);
        Assert.Equal(expected, terms.CreditLimit);
    }

    [Fact]
    public async Task Should_RefuseWrongAmountsAndOtherPeoplesBuyers()
    {
        Guid bob = await TradeAsync();
        Assert.Equal(HttpStatusCode.BadRequest, await SaveAsync(Alice, "Net30", "Net30", -1));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveAsync(Alice, "Net30", "Net30", 1.005m));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveAsync(Alice, "Net31", "Net30", null));
        Assert.Equal(["PaymentInstructions"], await ErrorsAsync(Alice.PutAsJsonAsync(
            Credit, new { businessTerm = "Net30", privateTerm = "Net30", paymentInstructions = new string('x', 501) })));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveBuyerAsync(Alice, bob, null, "Own", null));
        Assert.Equal(HttpStatusCode.NotFound, await SaveBuyerAsync(Carol, bob, null, "Standard", null, "Blocked"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Carol.GetAsync($"{Credit}/buyers/{bob}")));
        Assert.Empty((await Carol.GetFromJsonAsync<JsonElement>(Credit)).GetProperty("buyers").EnumerateArray());
        SwitchTo(Bob, "Customer");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Bob.GetAsync(Credit)));
        Assert.Equal(HttpStatusCode.Forbidden, await SaveAsync(Bob, "Net30", "Net30", null));
    }

    [Fact]
    public async Task Should_TellABuyerOnHold_And_HideEverythingFromABlockedOne()
    {
        const string catalogue = "/api/v1/catalogue";
        Assert.Null(await AddAsync(Bob, Carrots, 5));
        Guid bob = await TradeAsync();
        await SaveBuyerAsync(Alice, bob, null, "Standard", null, "OnHold");
        JsonElement seller = (await CartAsync(Bob)).GetProperty("sellers")[0];
        Assert.True(seller.GetProperty("isOnHold").GetBoolean());
        Assert.Equal("trade@example.ie", seller.GetProperty("contactEmail").GetString());
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Bob.GetAsync($"{catalogue}/products/{Carrots}")));

        await ChangeProductAsync(Parsnips, product => product.Available = 0);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsync($"{catalogue}/products/{Parsnips}/restock", null)));
        Guid image = (await Bob.GetFromJsonAsync<JsonElement>($"{catalogue}/products/{Carrots}")).GetProperty("images")[0].GetGuid();
        await SaveBuyerAsync(Alice, bob, null, "Standard", null, "Blocked");
        foreach (string path in new[]
                 { $"products/{Carrots}", $"products/{Carrots}/images/{image}", $"sellers/{Farm}/Wholesaler" })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Bob.GetAsync($"{catalogue}/{path}")));
            Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Carol.GetAsync($"{catalogue}/{path}")));
        }

        Assert.Equal(["Bread"], await SearchAsync(Bob));
        Assert.Equal(["Bread", "Carrots", "Parsnips"], await SearchAsync(Carol));
        Assert.Contains("isn't for sale", await AddAsync(Bob, Carrots, 5));
        seller = (await CartAsync(Bob)).GetProperty("sellers")[0];
        Assert.Equal(JsonValueKind.Null, seller.GetProperty("name").ValueKind);
        Assert.Equal("Withdrawn", seller.GetProperty("lines")[0].GetProperty("problem").GetString());
        Assert.False(seller.GetProperty("isOnHold").GetBoolean());

        // They asked to hear when parsnips are back, but no longer may.
        await ChangeProductAsync(Parsnips, product => product.Available = 9);
        await WithAsync<RestockNotifications, int>(async job =>
        {
            await job.QueueReadyAsync(null, CancellationToken.None);
            return 0;
        });
        Assert.Equal(0, await WithAsync<CatalogueDbContext, int>(db => db.RestockRequests.CountAsync()));
        Assert.Equal(0, await WithAsync<CatalogueDbContext, int>(db => db.OutgoingAlerts.CountAsync()));

        await SaveBuyerAsync(Alice, bob, null, "Standard", null);
        Assert.Equal(["Bread", "Carrots", "Parsnips"], await SearchAsync(Bob));

        async Task<string[]> SearchAsync(HttpClient client) =>
        [
            .. (await client.GetFromJsonAsync<JsonElement>($"{catalogue}/products")).GetProperty("products").EnumerateArray()
                .Select(product => product.GetProperty("name").GetString()!).Order()
        ];
    }

    [Fact]
    public async Task Should_ExportToBothSides_But_NotThatTheyAreBlocked_And_EraseBoth()
    {
        Guid bob = await TradeAsync(), alice = await MemberIdAsync(Alice);
        await SaveAsync(Alice, "Net14", "Net7", 75);
        await SaveBuyerAsync(Alice, bob, "Net7", "Own", 12.34m, "OnHold");
        Assert.Contains("Bobby", await ExportAsync(alice, "creditSettings"));
        Assert.Contains("Market farm", await ExportAsync(bob, "sellerTerms"));
        Assert.Contains("12.34", await ExportAsync(bob, "sellerTerms"));
        Assert.Equal("[]", await ExportAsync(bob, "creditSettings"));
        await SaveBuyerAsync(Alice, bob, "Net7", "Own", 12.34m, "Blocked");
        Assert.Equal("[]", await ExportAsync(bob, "sellerTerms"));

        await EraseAsync(bob);
        Assert.Equal(0, await WithAsync<OrderingDbContext, int>(db => db.BuyerAccounts.CountAsync()));
        await TradeAsync();
        await EraseAsync(alice);
        Assert.Equal(0, await WithAsync<OrderingDbContext, int>(db => db.BuyerAccounts.CountAsync()));
        Assert.Equal(0, await WithAsync<OrderingDbContext, int>(db => db.CreditSettings.CountAsync()));
    }

    private Task<int> EraseAsync(Guid member) =>
        WithAsync<IOrderingDirectory, int>(async ordering =>
        {
            await ordering.EraseAsync(member, CancellationToken.None);
            return 0;
        });

    private async Task<string> ExportAsync(Guid member, string key)
    {
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        OrderingData data = scope.ServiceProvider.GetServices<IMemberDataSource>().OfType<OrderingData>().Single();
        var subject = new ExportedMember(member, "test-account");
        PendingExportSections pending = await data.CollectAsync(subject, CancellationToken.None);
        IMemberDirectory directory = scope.ServiceProvider.GetRequiredService<IMemberDirectory>();
        ExportedNames names = await directory.FindExportedNamesAsync(subject, pending.MemberIds, CancellationToken.None);
        ExportSection section = pending.Build(names).Single(part => part.Key == key);
        return JsonSerializer.Serialize(section.Content);
    }

    /// <summary>Bob becomes a buyer of Alice, as a first order will do.</summary>
    private async Task<Guid> TradeAsync()
    {
        Guid bob = await MemberIdAsync(Bob);
        await WithAsync<OrderingDbContext, int>(db =>
        {
            db.BuyerAccounts.Add(new BuyerAccount { BusinessId = Farm, BuyerId = bob, CreatedAtUtc = Clock.GetUtcNow() });
            return db.SaveChangesAsync();
        });
        return bob;
    }

    private async Task<string?> TermAsync() =>
        (await CartAsync(Bob)).GetProperty("sellers")[0].GetProperty("term").GetString();

    private static Task<HttpStatusCode> SaveAsync(HttpClient client, string businessTerm, string privateTerm, decimal? creditLimit) =>
        StatusOfAsync(client.PutAsJsonAsync(Credit, new { businessTerm, privateTerm, creditLimit }));

    private static Task<HttpStatusCode> SaveBuyerAsync(
        HttpClient client, Guid buyer, string? term, string limitChoice, decimal? creditLimit, string status = "Active") =>
        StatusOfAsync(client.PutAsJsonAsync($"{Credit}/buyers/{buyer}", new { term, limitChoice, creditLimit, status }));
}
