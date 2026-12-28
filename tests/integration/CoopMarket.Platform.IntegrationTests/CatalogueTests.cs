using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class CatalogueTests(SqlServerFixture sqlServer) : LadderTests(sqlServer)
{
    internal const string Path = "/api/v1/catalogue/me/products";

    internal static DraftRequest Draft(string sku) =>
        new("Carrots", sku, "Fresh carrots", "box", 5, null, "Vegetables", false);

    [Fact]
    public async Task Should_SeparateFreePaidAndUnavailableCountiesAndProtectSettings()
    {
        const string url = "/api/v1/catalogue/me/delivery";
        await ChooseAsync(Alice, "Retailer", "Wholesaler");
        await ChooseAsync(Bob, "Wholesaler");
        await ChooseAsync(Carol, "Customer");
        var first = await Alice.GetFromJsonAsync<DeliveryInput>(url);
        Assert.Equal(32, first!.Fees!.Count);
        Assert.All(first.Fees.Values, fee => Assert.Null(fee));
        var input = new DeliveryInput(Guid.Empty, true, new() { ["Antrim"] = 0, ["Cork"] = 4.50m });
        Assert.Equal(HttpStatusCode.Forbidden, (await Carol.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Carol.PutAsJsonAsync(url, input)).StatusCode);
        foreach (var fees in new Dictionary<string, decimal?>[]
                 { new() { ["Unknown"] = 1 }, new() { ["Cork"] = -1 }, new() { ["Down"] = 0.001m } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PutAsJsonAsync(url, input with { Fees = fees })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Alice.PutAsJsonAsync(url, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Alice.PutAsJsonAsync(url, input)).StatusCode);
        Alice.DefaultRequestHeaders.Add("X-Active-Role", "Wholesaler");
        var saved = await Alice.GetFromJsonAsync<DeliveryInput>(url);
        Assert.True(saved!.Collection);
        Assert.Equal(0m, saved.Fees!["Antrim"]);
        Assert.Equal(4.5m, saved.Fees["Cork"]);
        Assert.Null(saved.Fees["Dublin"]);
        Assert.Null((await Bob.GetFromJsonAsync<DeliveryInput>(url))!.Fees!["Cork"]);
        saved.Fees["Cork"] = null;
        Assert.Equal(HttpStatusCode.NoContent, (await Alice.PutAsJsonAsync(url, saved)).StatusCode);
        Assert.Null((await Alice.GetFromJsonAsync<DeliveryInput>(url))!.Fees!["Cork"]);
    }

    [Fact]
    public async Task Should_PublishOnlyReadyOptedInDraftsAndRespectSellerVisibility()
    {
        await ChooseAsync(Alice, "Wholesaler");
        using var bitmap = new SkiaSharp.SKBitmap(20, 10);
        using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        async Task<JsonElement> ProductAsync(string sku) =>
            (await Alice.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products")
                .EnumerateArray().Single(p => p.GetProperty("sku").GetString() == sku);

        foreach (var sku in new[] { "READY", "PRIVATE", "NOPRICE", "NOIMAGE" })
        {
            using var draft = await Alice.PostAsJsonAsync(Path, Draft(sku) with { PublishOnCompletion = sku != "PRIVATE" });
            draft.EnsureSuccessStatusCode();
            var product = await ProductAsync(sku);
            string url = $"{Path}/{product.GetProperty("id").GetGuid()}";
            if (sku != "NOIMAGE")
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(product.GetProperty("version").GetString()!), "version");
                form.Add(new ByteArrayContent(png.ToArray()), "photos", "photo.png");
                using var image = await Alice.PostAsync($"{url}/images", form);
                image.EnsureSuccessStatusCode();
            }
            if (sku != "NOPRICE")
            {
                var price = new PriceInput((await ProductAsync(sku)).GetProperty("version").GetString()!,
                    8m, 0m, null, null, null, []);
                using var priced = await Alice.PutAsJsonAsync($"{url}/prices", price);
                priced.EnsureSuccessStatusCode();
            }
        }

        Guid memberId = (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me")).GetProperty("memberId").GetGuid();
        var business = await WithAsync<ICommerceDirectory, SellerBusiness?>(d => d.FindBusinessAsync(memberId, default));
        Assert.NotNull(business);
        Task<List<VisibleSeller>> SellersAsync() => WithAsync<ICommerceDirectory, List<VisibleSeller>>(
            d => d.VisibleSellersAsync([business.Id], default));
        Assert.Empty(await SellersAsync());
        using var profile = await Alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Farm", contactEmail = "farm@example.ie", isNotVatRegistered = true,
            addressLine1 = "2 Main Street", place = "Cobh, Co. Cork"
        });
        profile.EnsureSuccessStatusCode();
        Assert.Equal("Farm", Assert.Single(await SellersAsync()).Name);
        Assert.Equal("Active", (await ProductAsync("READY")).GetProperty("state").GetString());
        foreach (var sku in new[] { "PRIVATE", "NOPRICE", "NOIMAGE" })
        {
            var item = await ProductAsync(sku);
            Assert.Equal("Draft", item.GetProperty("state").GetString());
            Assert.False(item.GetProperty("publishOnCompletion").GetBoolean());
        }
        await WithAsync<ICommerceDirectory, int>(async directory =>
        {
            await directory.SetHiddenAsync(memberId, true, default);
            return 0;
        });
        Assert.Empty(await SellersAsync());
    }

    [Fact]
    public async Task Should_KeepDraftsPrivate_BeforeAndAfterProfileCompletion()
    {
        await ChooseAsync(Alice, "Wholesaler");
        await ChooseAsync(Bob, "Retailer");
        await ChooseAsync(Carol, "Customer");
        using var created = await Alice.PostAsJsonAsync(Path, Draft(" BOX-1 ") with { PublishOnCompletion = true });
        created.EnsureSuccessStatusCode();
        var catalogue = await Alice.GetFromJsonAsync<JsonElement>(Path);
        Assert.False(catalogue.GetProperty("complete").GetBoolean());
        var product = Assert.Single(catalogue.GetProperty("products").EnumerateArray());
        Assert.Equal("BOX-1", product.GetProperty("sku").GetString());
        Assert.Equal("Draft", product.GetProperty("state").GetString());
        Assert.True(product.GetProperty("publishOnCompletion").GetBoolean());
        Assert.Empty((await Bob.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await Carol.GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Carol.PostAsJsonAsync(Path, Draft("C"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PostAsJsonAsync(Path, Draft("box-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bob.PostAsJsonAsync(Path, Draft("BOX-1"))).StatusCode);

        Guid parent = product.GetProperty("categoryId").GetGuid();
        using var child = await Alice.PostAsJsonAsync(Path, Draft("BOX-2") with { CategoryId = parent, NewCategory = "Roots" });
        child.EnsureSuccessStatusCode();
        using var profile = await Alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Farm", contactEmail = "farm@example.ie", isNotVatRegistered = true,
            addressLine1 = "2 Main Street", place = "Cobh, Co. Cork"
        });
        profile.EnsureSuccessStatusCode();
        var after = await Alice.GetFromJsonAsync<JsonElement>(Path);
        Assert.True(after.GetProperty("complete").GetBoolean());
        var products = after.GetProperty("products").EnumerateArray().ToArray();
        Assert.Equal(2, products.Length);
        Assert.All(products, p => Assert.Equal("Draft", p.GetProperty("state").GetString())); // Neither has a photo.
        Assert.Contains(products, p => !p.GetProperty("publishOnCompletion").GetBoolean());
        Assert.Contains(after.GetProperty("categories").EnumerateArray(),
            c => c.GetProperty("path").GetString() == "Vegetables / Roots");
    }

    [Fact]
    public async Task Should_RequireValidProductDetailsAndScopeEditingToSellerRole()
    {
        await ChooseAsync(Alice, "Retailer", "Wholesaler", "Salesperson");
        using var invalid = await Alice.PostAsJsonAsync(Path, Draft("") with
        {
            Name = " ", Description = null, Unit = "", MinimumOrderQuantity = 0, CategoryId = Guid.NewGuid()
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var errors = (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (string field in new[] { "name", "sku", "unit", "description", "minimumOrderQuantity", "categoryId" })
            Assert.True(errors.TryGetProperty(field, out _), field);
        using var saved = await Alice.PostAsJsonAsync(Path, Draft("STOCK1"));
        saved.EnsureSuccessStatusCode();
        Alice.DefaultRequestHeaders.Add("X-Active-Role", "Wholesaler");
        Assert.Empty((await Alice.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PostAsJsonAsync(Path, Draft("stock1"))).StatusCode);
        Alice.DefaultRequestHeaders.Remove("X-Active-Role");
        Alice.DefaultRequestHeaders.Add("X-Active-Role", "Salesperson");
        Assert.Equal(HttpStatusCode.Forbidden, (await Alice.GetAsync(Path)).StatusCode);
    }

    [Fact]
    public async Task Should_ManageImagesAndPublicationOnlyForOwner_AndDetectStaleChanges()
    {
        await ChooseAsync(Alice, "Retailer");
        await ChooseAsync(Bob, "Retailer");
        using var business = await Alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Farm", contactEmail = "farm@example.ie", isNotVatRegistered = true,
            addressLine1 = "2 Main Street", place = "Cobh, Co. Cork"
        });
        business.EnsureSuccessStatusCode();
        using var draft = await Alice.PostAsJsonAsync(Path, Draft("TEST"));
        draft.EnsureSuccessStatusCode();
        var original = await ReadProductAsync();
        string url = $"{Path}/{original.GetProperty("id").GetGuid()}";

        async Task<HttpStatusCode> ChangeAsync(string action, Guid? imageId = null, bool confirm = false)
        {
            string? version = (await ReadProductAsync()).GetProperty("version").GetString();
            using var result = await Alice.PostAsJsonAsync($"{url}/actions", new { version, action, imageId, confirm });
            return result.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync("publish"));
        using var bitmap = new SkiaSharp.SKBitmap(20, 10);
        using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        async Task<HttpStatusCode> UploadAsync(byte[] content, int count)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent((await ReadProductAsync()).GetProperty("version").GetString()!), "version");
            for (int i = 0; i < count; i++)
                form.Add(new ByteArrayContent(content), "photos", "photo.png");
            using var result = await Alice.PostAsync($"{url}/images", form);
            return result.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await UploadAsync([1, 2, 3], 1));
        Assert.Equal(HttpStatusCode.BadRequest, await UploadAsync(new byte[10 * 1024 * 1024 + 1], 1));
        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(png.ToArray(), 2));
        Assert.Equal(HttpStatusCode.BadRequest, await UploadAsync(png.ToArray(), 9));
        Guid[] ids = (await ReadProductAsync()).GetProperty("imageIds").Deserialize<Guid[]>()!;
        Assert.Equal(2, ids.Length);
        using var photo = await Alice.GetAsync($"{url}/images/{ids[0]}");
        Assert.Equal("image/jpeg", photo.Content.Headers.ContentType?.MediaType);
        Assert.True(photo.Headers.CacheControl?.Private);
        Assert.Equal(TimeSpan.FromDays(1), photo.Headers.CacheControl?.MaxAge);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, $"{url}/images/{ids[0]}");
        conditional.Headers.IfNoneMatch.Add(photo.Headers.ETag!);
        using var unchanged = await Alice.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        using var denied = new HttpRequestMessage(HttpMethod.Get, $"{url}/images/{ids[0]}");
        denied.Headers.IfNoneMatch.Add(photo.Headers.ETag!);
        using var forbidden = await Bob.SendAsync(denied);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Null(forbidden.Headers.ETag);
        Assert.Null(forbidden.Headers.CacheControl);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bob.PutAsJsonAsync(url, Draft("OTHER"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("earlier", ids[1]));
        Assert.Equal(ids[1], (await ReadProductAsync()).GetProperty("imageIds")[0].GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync("publish"));
        var price = new PriceInput((await ReadProductAsync()).GetProperty("version").GetString()!,
            8m, 0m, null, null, null, []);
        Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PutAsJsonAsync($"{url}/prices",
            price with { Tiers = [new(null, 2, 5m)] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Alice.PutAsJsonAsync($"{url}/prices",
            price with { VatRate = 23m })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Alice.PutAsJsonAsync($"{url}/prices", price)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("publish"));
        Assert.Equal(HttpStatusCode.Conflict, (await Alice.PutAsJsonAsync(url,
            Draft("STALE") with { Version = original.GetProperty("version").GetString() })).StatusCode);
        using var edit = await Alice.PutAsJsonAsync(url, Draft("NEW") with
        {
            Name = "Baby carrots", Version = (await ReadProductAsync()).GetProperty("version").GetString()
        });
        edit.EnsureSuccessStatusCode();
        var active = await ReadProductAsync();
        Assert.Equal("Active", active.GetProperty("state").GetString());
        Assert.Equal("Baby carrots", active.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("pause"));
        Assert.Equal("Paused", (await ReadProductAsync()).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("publish"));
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("remove", ids[0]));
        Assert.Equal("Active", (await ReadProductAsync()).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("remove", ids[1]));
        Assert.Equal("Draft", (await ReadProductAsync()).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync("delete"));
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync("delete", confirm: true));
        Assert.Empty((await Alice.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products").EnumerateArray());
    }

    [Fact]
    public async Task Should_KeepPricingConfigurationPrivate_AndReplaceTiers()
    {
        await ChooseAsync(Alice, "Wholesaler");
        await ChooseAsync(Bob, "Wholesaler");
        using var response = await Alice.PostAsJsonAsync(Path, Draft("WHOLESALE"));
        response.EnsureSuccessStatusCode();
        var product = await ReadProductAsync();
        string url = $"{Path}/{product.GetProperty("id").GetGuid()}/prices";
        var price = new PriceInput(product.GetProperty("version").GetString()!, 10, 23, null, null, null,
            [new(null, 5, 9), new(CoopMarket.Api.Modules.Commerce.Data.CommerceRole.Retailer, 1, 7)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bob.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bob.PutAsJsonAsync(url, price)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Alice.PutAsJsonAsync(url, price)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Alice.PutAsJsonAsync(url, price)).StatusCode);
        var saved = await Alice.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(2, saved.GetProperty("tiers").GetArrayLength());
        Assert.Equal(4, saved.GetProperty("preview").GetArrayLength());
        var next = price with { Version = saved.GetProperty("version").GetString()!, Tiers = [new(null, 5, 8)] };
        Assert.Equal(HttpStatusCode.NoContent, (await Alice.PutAsJsonAsync(url, next)).StatusCode);
        var updated = await Alice.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(8m, Assert.Single(updated.GetProperty("tiers").EnumerateArray()).GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task Should_TrackDraftStockAndNotifyOnEachCrossing_RespectingBusinessEmailPreference()
    {
        await ChooseAsync(Alice, "Wholesaler");
        await ChooseAsync(Bob, "Retailer");
        string name = new('X', 160);
        using var created = await Alice.PostAsJsonAsync(Path, Draft("STOCK") with { Name = name });
        created.EnsureSuccessStatusCode();
        var id = (await ReadProductAsync()).GetProperty("id").GetGuid();
        string url = $"{Path}/{id}/inventory";
        var first = await Alice.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(10, first.GetProperty("lowStockThreshold").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("stockUpdatedAtUtc").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bob.GetAsync(url)).StatusCode);
        var input = new StockInput(first.GetProperty("version").GetString()!, 40, 20, true);
        Assert.Equal(HttpStatusCode.Forbidden, (await Bob.PutAsJsonAsync(url, input)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Alice.PutAsJsonAsync(url, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Alice.PutAsJsonAsync(url, input)).StatusCode);

        async Task SetAsync(int quantity)
        {
            var current = await Alice.GetFromJsonAsync<JsonElement>(url);
            var change = input with { Version = current.GetProperty("version").GetString()!, Available = quantity };
            using var result = await Alice.PutAsJsonAsync(url, change);
            result.EnsureSuccessStatusCode();
        }

        Assert.Empty(await AlertsAsync(Alice));
        await SetAsync(20);
        Assert.Equal("Low stock", (await ReadProductAsync()).GetProperty("stockStatus").GetString());
        await SetAsync(19);
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "LowStock");
        await DispatchAsync();
        var warning = Assert.Single(EmailSender.Sent);
        Assert.Contains(name, warning.Body);
        Assert.Contains("20 units left", warning.Body);
        Assert.Contains($"/products/{id}/inventory", warning.Body);

        using var optOut = await Alice.PutAsJsonAsync("/api/v1/alerts/email-preferences", new
        {
            requestsAndMessages = true, loansAndReturns = true, reviewsAndVouches = true,
            reportsAndClaims = true, business = false
        });
        optOut.EnsureSuccessStatusCode();
        await SetAsync(40);
        await SetAsync(0);
        await DispatchAsync();
        Assert.Single(EmailSender.Sent);
        Assert.Equal(2, (await AlertsAsync(Alice)).Count(a => Read(a).Item1 == "LowStock"));
        var last = await Alice.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("Out of stock", last.GetProperty("stockStatus").GetString());
        Assert.True(last.GetProperty("autoHide").GetBoolean());
        Assert.True(last.GetProperty("stockUpdatedAtUtc").GetDateTimeOffset() <= Clock.GetUtcNow());
    }

    private Task DispatchAsync() =>
        WithAsync<CoopMarket.Api.Modules.Alerts.AlertEmailDispatcher, int>(async dispatcher =>
        {
            await dispatcher.SendWaitingAsync(CancellationToken.None);
            return 0;
        });

    private async Task<JsonElement> ReadProductAsync() =>
        Assert.Single((await Alice.GetFromJsonAsync<JsonElement>(Path)).GetProperty("products").EnumerateArray());

    private static async Task ChooseAsync(HttpClient client, params string[] roles)
    {
        using var response = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles, defaultRole = roles[0] });
        response.EnsureSuccessStatusCode();
    }
}
