using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class BuyerCatalogueTests(SqlServerFixture sqlServer, Xunit.Abstractions.ITestOutputHelper output) : LadderTests(sqlServer)
{
    private const string Path = "/api/v1/catalogue/products";
    private readonly Guid _item = Guid.NewGuid(), _image = Guid.NewGuid(), _root = Guid.NewGuid();
    private Guid _business;

    private async Task PrepareAsync()
    {
        async Task RoleAsync(HttpClient client, string role)
        {
            using var response = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { role } });
            response.EnsureSuccessStatusCode();
        }
        await RoleAsync(Alice, "Wholesaler");
        await RoleAsync(Bob, "Retailer");
        await RoleAsync(Carol, "Customer");
        using var business = await Alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Market farm", contactEmail = "farm@example.ie", vatNumber = "IE1234567T",
            addressLine1 = "2 Main Street", place = "Cobh, Co. Cork"
        });
        business.EnsureSuccessStatusCode();
        _business = (await business.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await WithAsync<CatalogueDbContext, int>(db =>
        {
            var parent = new Category { Id = _root, Name = "Produce" };
            var child = new Category { Id = Guid.NewGuid(), ParentId = _root, Name = "Roots" };
            db.Categories.AddRange(parent, child);
            var delivery = new DeliverySettings { BusinessId = _business, Collection = true, Version = Guid.NewGuid() };
            delivery.Fees.Add(new DeliveryFee { County = "Cork", Amount = 0 });
            db.DeliverySettings.Add(delivery);
            Product Add(string name, Guid id, int quantity, ProductState state)
            {
                var product = new Product
                {
                    Id = id, BusinessId = _business, SellerRole = CommerceRole.Wholesaler, Category = child,
                    Name = name, Unit = "box", Sku = name, Description = "Grown outdoors", Highlights = "Hand picked",
                    Specifications = "Box of twelve", Brand = "Glen", Tags = "seasonal, irish",
                    MinimumOrderQuantity = 5, Available = quantity, UnitPrice = 10m, VatRate = 23m,
                    State = state, CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow()
                };
                product.Images.Add(new ProductImage { Id = id == _item ? _image : Guid.NewGuid(), Content = [1, 2, 3] });
                db.Products.Add(product);
                return product;
            }
            var carrots = Add("Carrots", _item, 25, ProductState.Active);
            carrots.Tiers.Add(new PriceTier { Quantity = 1, Price = 8, Role = CommerceRole.Retailer });
            carrots.Tiers.Add(new PriceTier { Quantity = 5, Price = 7, Role = CommerceRole.Retailer });
            Add("Parsnips", Guid.NewGuid(), 0, ProductState.Active);
            Add("Hidden", Guid.NewGuid(), 0, ProductState.Active).AutoHide = true;
            Add("Paused", Guid.NewGuid(), 20, ProductState.Paused);
            Add("Draft", Guid.NewGuid(), 20, ProductState.Draft);
            return db.SaveChangesAsync();
        });
    }

    private static async Task<JsonElement[]> SearchAsync(HttpClient buyer, string query = "") =>
        (await buyer.GetFromJsonAsync<JsonElement>($"{Path}?{query}")).GetProperty("products").EnumerateArray().ToArray();

    [Fact]
    public async Task Should_NotifyOncePerBuyerAndRespectCancellationsAndBusinessEmail()
    {
        await PrepareAsync();
        const string mine = "/api/v1/catalogue/me/restock";
        Assert.Equal(HttpStatusCode.Conflict, (await Bob.PutAsync($"{Path}/{_item}/restock", null)).StatusCode);
        var empty = Assert.Single(await SearchAsync(Bob, "stock=out"));
        var id = empty.GetProperty("id").GetGuid();
        string url = $"{Path}/{id}/restock";
        Assert.Equal(HttpStatusCode.NoContent, (await Bob.PutAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Bob.PutAsync(url, null)).StatusCode);
        Assert.Single((await Bob.GetFromJsonAsync<JsonElement>(mine)).EnumerateArray());
        Assert.Empty((await Alice.GetFromJsonAsync<JsonElement>(mine)).EnumerateArray());
        Assert.False((await Alice.GetFromJsonAsync<JsonElement>($"{Path}/{id}")).GetProperty("subscribed").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await Carol.PutAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Carol.DeleteAsync(url)).StatusCode);
        Assert.Empty((await Carol.GetFromJsonAsync<JsonElement>(mine)).EnumerateArray());
        Assert.True((await Bob.GetFromJsonAsync<JsonElement>($"{Path}/{id}")).GetProperty("subscribed").GetBoolean());

        async Task StockAsync(int quantity)
        {
            string stock = $"/api/v1/catalogue/me/products/{id}/inventory";
            var current = await Alice.GetFromJsonAsync<JsonElement>(stock);
            using var result = await Alice.PutAsJsonAsync(stock,
                new StockInput(current.GetProperty("version").GetString()!, quantity, 10, true));
            result.EnsureSuccessStatusCode();
        }
        // Does what the jobs do every minute. Moving the clock would start them as well, and then the job and this test could
        // both send the same email. The API also looks for restocks after its response, so either may be the first to find one.
        async Task NotifyAsync(int expected)
        {
            await WaitUntilAsync(async () =>
            {
                await WithAsync<RestockNotifications, int>(async restock =>
                {
                    await restock.QueueReadyAsync(null, default);
                    return 0;
                });
                await WithAsync<AlertSender<CatalogueDbContext>, int>(async alerts =>
                {
                    await alerts.DeliverAsync(default);
                    return 0;
                });
                return (await AlertsAsync(Bob)).Count(a => Read(a).Item1 == "BackInStock") == expected;
            });
            await WithAsync<AlertEmailDispatcher, int>(async dispatcher =>
            {
                await dispatcher.SendWaitingAsync(default);
                return 0;
            });
        }

        await StockAsync(5);
        await StockAsync(8);
        await NotifyAsync(expected: 1);
        Assert.Empty((await Bob.GetFromJsonAsync<JsonElement>(mine)).EnumerateArray());
        Assert.Empty(await AlertsAsync(Carol));
        var alert = Read(Assert.Single(await AlertsAsync(Bob)));
        Assert.Equal("BackInStock", alert.Item1);
        Assert.Equal(id, alert.Item2);
        var email = Assert.Single(EmailSender.Sent);
        Assert.Equal("bob@example.com", email.To);
        Assert.Contains("Parsnips", email.Body);
        Assert.Contains($"/catalogue/{id}", email.Body);

        await StockAsync(0);
        Assert.Empty(await SearchAsync(Bob, "stock=out"));
        using var settings = await Bob.PutAsJsonAsync("/api/v1/alerts/email-preferences", new
        {
            requestsAndMessages = true, loansAndReturns = true, reviewsAndVouches = true,
            reportsAndClaims = true, business = false
        });
        settings.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await Bob.PutAsync(url, null)).StatusCode);
        await StockAsync(6);
        await NotifyAsync(expected: 2);
        Assert.Single(EmailSender.Sent);
        Assert.Equal(2, (await AlertsAsync(Bob)).Count(a => Read(a).Item1 == "BackInStock"));
    }

    [Fact]
    public async Task Should_HoldSubscriptionsWhilePausedAndQueueOnRepublication()
    {
        await PrepareAsync();
        Guid id = Assert.Single(await SearchAsync(Bob, "stock=out")).GetProperty("id").GetGuid();
        string url = $"{Path}/{id}/restock";
        Assert.Equal(HttpStatusCode.NoContent, (await Carol.PutAsync(url, null)).StatusCode);
        Task StateAsync(ProductState state) => WithAsync<CatalogueDbContext, int>(db =>
            db.Products.Where(p => p.Id == id).ExecuteUpdateAsync(set =>
                set.SetProperty(p => p.Available, 10).SetProperty(p => p.State, state)));
        Task QueueAsync() => WithAsync<RestockNotifications, int>(async job =>
        {
            await job.QueueReadyAsync(null, default);
            return 0;
        });
        await StateAsync(ProductState.Paused);
        await QueueAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await Bob.PutAsync(url, null)).StatusCode);
        var mine = await Carol.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/restock");
        Assert.Equal(JsonValueKind.Null, Assert.Single(mine.EnumerateArray()).GetProperty("name").ValueKind);
        await StateAsync(ProductState.Active);
        await QueueAsync();
        await QueueAsync();
        Assert.Equal(1, await WithAsync<CatalogueDbContext, int>(db => db.OutgoingAlerts.CountAsync(a => a.SubjectId == id)));
        Assert.Equal(0, await WithAsync<CatalogueDbContext, int>(db => db.RestockRequests.CountAsync()));
    }

    [Fact]
    public async Task Should_CountVisibleDescendantsAndDiscloseOnlyTheBuyersPricesOnDetail()
    {
        await PrepareAsync();
        async Task<int> CountAsync(HttpClient client)
        {
            var results = await client.GetFromJsonAsync<JsonElement>($"{Path}?category={_root}");
            var parent = results.GetProperty("categories").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == _root);
            return parent.GetProperty("count").GetInt32();
        }
        Assert.Equal(1, await CountAsync(Carol));
        Assert.Equal(2, await CountAsync(Bob));
        string product = $"{Path}/{_item}";
        var trade = await Bob.GetFromJsonAsync<JsonElement>(product);
        Assert.Equal(2, trade.GetProperty("price").GetProperty("tiers").GetArrayLength());
        Assert.Equal(7m, trade.GetProperty("price").GetProperty("unitPrice").GetDecimal());
        Assert.Equal("Hand picked", trade.GetProperty("highlights").GetString());
        Assert.Equal("Box of twelve", trade.GetProperty("specifications").GetString());
        Assert.Equal(["Produce", "Roots"], trade.GetProperty("breadcrumbs").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(_image, trade.GetProperty("images")[0].GetGuid());
        using var commands = new SqlCommandCounter();
        var customer = await Carol.GetFromJsonAsync<JsonElement>($"{product}?quantity=10");
        Assert.DoesNotContain(commands.Commands, sql => sql.Contains("[catalogue].[Categories]"));
        Assert.Single(commands.Commands, sql => sql.Contains("[catalogue].[Products]") &&
            sql.Contains("[ProductImages]") && sql.Contains("[RestockRequests]"));
        Assert.Empty(customer.GetProperty("price").GetProperty("tiers").EnumerateArray());
        Assert.Equal(12.30m, customer.GetProperty("price").GetProperty("unitPrice").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest, (await Carol.GetAsync($"{product}?quantity=4")).StatusCode);
        string seller = $"/api/v1/catalogue/sellers/{_business}/Wholesaler";
        var profile = await Carol.GetFromJsonAsync<JsonElement>(seller);
        Assert.Equal("farm@example.ie", profile.GetProperty("business").GetProperty("contactEmail").GetString());
        Assert.Equal("IE1234567T", profile.GetProperty("business").GetProperty("vatNumber").GetString());
        Assert.Equal(0m, profile.GetProperty("fees").GetProperty("Cork").GetDecimal());
        Assert.True(profile.GetProperty("collection").GetBoolean());
        var combined = await Carol.GetFromJsonAsync<JsonElement>($"{seller}?page=1");
        Assert.Empty(combined.GetProperty("reviews").GetProperty("ratings").EnumerateArray());
        await WithAsync<CommerceDbContext, int>(db => db.Businesses.Where(b => b.Id == _business)
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.IsHidden, true)));
        Assert.Equal(0, await CountAsync(Carol));
        Assert.Equal(HttpStatusCode.NotFound, (await Carol.GetAsync(product)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Carol.GetAsync(seller)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Carol.GetAsync($"{product}/images/{_image}")).StatusCode);
    }

    [Fact]
    public async Task Should_PageNarrowCardsInSql_AndLoadOnlyTheReturnedPriceTiers()
    {
        await PrepareAsync();
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Guid category = await db.Products.Where(p => p.Id == _item).Select(p => p.CategoryId).SingleAsync();
            for (int i = 0; i < 998; i++)
            {
                var product = new Product
                {
                    Id = Guid.NewGuid(), BusinessId = _business, SellerRole = CommerceRole.Wholesaler, CategoryId = category,
                    Name = $"Box {i:D3}", Sku = $"pack-{i}", Description = new string('x', 1600), Unit = "each",
                    MinimumOrderQuantity = 1, Available = 20, UnitPrice = 10, State = ProductState.Active,
                    CreatedAtUtc = Clock.GetUtcNow()
                };
                product.Images.Add(new ProductImage { Id = Guid.NewGuid(), Content = [1] });
                product.Tiers.Add(new PriceTier { Quantity = 1, Role = CommerceRole.Retailer, Price = 3 });
                db.Products.Add(product);
            }
            return await db.SaveChangesAsync();
        });

        // Compare the same retailer and county against the earlier full product and tier projection.
        string connection = await WithAsync<CatalogueDbContext, string>(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE STATISTICS catalogue.Products WITH FULLSCAN");
            return db.Database.GetConnectionString()!;
        });
        using var baseline = new SqlCommandCounter(currentFlowOnly: true);
        var all = await WithAsync<CatalogueDbContext, BuyerCatalogue.ProductCandidate[]>(db =>
            BuyerCatalogue.Published(db).Where(p => p.Available > p.Reserved || !p.AutoHide)
                .Where(p => db.DeliverySettings.Any(s => s.BusinessId == p.BusinessId && s.Fees.Any(f => f.County == "Cork")))
                .Include(p => p.Tiers.Where(t => t.Role == null || t.Role == CommerceRole.Retailer))
                .Select(p => new BuyerCatalogue.ProductCandidate(p, p.Images.OrderBy(i => i.Position).Select(i => i.Id).First()))
                .ToArrayAsync());
        Assert.Equal(1000, all.Length);
        var original = Assert.Single(baseline.CapturedCommands, c => c.CommandText.Contains("[catalogue].[Products]"));
        var originalPlan = await SqlReadPlan.CaptureAsync(connection, original);

        using var counter = new SqlCommandCounter();
        using var response = await Bob.GetAsync($"{Path}?number=2&county=Cork");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1000, result.GetProperty("total").GetInt32());
        Assert.True(result.GetProperty("hasMore").GetBoolean());
        var page = result.GetProperty("products").EnumerateArray().ToArray();
        Assert.Equal(24, page.Length);
        Assert.Equal("Box 024", page[0].GetProperty("name").GetString());
        Assert.All(page, card => Assert.Equal(3m, card.GetProperty("unitPrice").GetDecimal()));
        var pageQuery = Assert.Single(counter.Commands, sql => sql.Contains("[catalogue].[Products]") && sql.Contains("OFFSET"));
        Assert.Contains("FETCH NEXT", pageQuery);
        Assert.Contains("OPENJSON", pageQuery);
        foreach (var column in new[] { "Description", "Sku", "Brand", "Specifications", "Highlights", "Tags", "Version" })
            Assert.DoesNotContain($".[{column}]", pageQuery);
        Assert.Contains(counter.Commands, sql => sql.Contains("[catalogue].[Products]") && sql.Contains("COUNT(*)")
            && !sql.Contains("GROUP BY"));
        Assert.DoesNotContain("[Position]", pageQuery);
        Assert.Single(counter.Commands, sql => sql.Contains("[catalogue].[PriceTier]") &&
            sql.Contains("[ProductImages]") && sql.Contains("[Id] IN"));

        // Category counts and seller visibility run in both versions. Compare just the changed reads.
        var reads = counter.CapturedCommands.Where(c =>
            c.CommandText.Contains("[catalogue].[Products]") && !c.CommandText.Contains("GROUP BY") ||
            c.CommandText.Contains("[catalogue].[PriceTier]")).ToArray();
        Assert.Equal(3, reads.Length);
        long pagedReads = 0;
        foreach (var command in reads)
        {
            var plan = await SqlReadPlan.CaptureAsync(connection, command);
            output.WriteLine(plan.Breakdown());
            pagedReads += plan.LogicalReads;
        }
        output.WriteLine($"Catalogue logical reads for 1,000 matches: full {originalPlan.LogicalReads}, paged {pagedReads}.");
        Assert.True(pagedReads < originalPlan.LogicalReads,
            $"Count, page and tiers took {pagedReads} reads against {originalPlan.LogicalReads} before paging.");

        var sellerPage = await Alice.GetFromJsonAsync<JsonElement>($"{CatalogueTests.Path}?page=1");
        Assert.True(sellerPage.GetProperty("hasMore").GetBoolean());
        Assert.Equal(25, sellerPage.GetProperty("products").GetArrayLength());
        Assert.False(sellerPage.GetProperty("products")[0].TryGetProperty("description", out _));
        var low = await Alice.GetFromJsonAsync<JsonElement>($"{CatalogueTests.Path}?page=1&low=true");
        Assert.Equal(2, low.GetProperty("products").GetArrayLength());
        var edit = await Alice.GetFromJsonAsync<JsonElement>($"{CatalogueTests.Path}?page=1&edit={_item}");
        Assert.Equal("Grown outdoors", Assert.Single(edit.GetProperty("products").EnumerateArray()).GetProperty("description").GetString());

        using var priced = new SqlCommandCounter();
        var last = await Bob.GetFromJsonAsync<JsonElement>($"{Path}?number=42&min=3&max=3&sort=highest");
        Assert.Equal(998, last.GetProperty("total").GetInt32());
        Assert.False(last.GetProperty("hasMore").GetBoolean());
        Assert.Equal(14, last.GetProperty("products").GetArrayLength());
        Assert.Equal("Box 984", last.GetProperty("products")[0].GetProperty("name").GetString());
        Assert.Contains(priced.Commands, sql => sql.Contains("[PriceTier]") && sql.Contains("FETCH NEXT"));
    }

    [Fact]
    public async Task Should_ReadCategoriesOnce_When_SearchesNameUnknownCategories()
    {
        await PrepareAsync();
        Assert.Equal(2, (await SearchAsync(Bob)).Length);

        using (var counter = new SqlCommandCounter())
        {
            for (int i = 0; i < 3; i++)
                Assert.Empty(await SearchAsync(Bob, $"category={Guid.NewGuid()}"));
            Assert.DoesNotContain(counter.Commands, sql => sql.Contains("FROM [catalogue].[Categories]"));
        }

        // Another replica can add a category that this one hasn't cached. Its first product makes it known here.
        Guid added = Guid.NewGuid();
        await WithAsync<CatalogueDbContext, int>(db =>
        {
            db.Categories.Add(new Category { Id = added, ParentId = _root, Name = "Berries" });
            return db.SaveChangesAsync();
        });
        await WithAsync<CatalogueDbContext, int>(db => db.Products.Where(p => p.Id == _item)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.CategoryId, added)));
        Assert.Equal(_item, Assert.Single(await SearchAsync(Bob, $"category={added}")).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Should_FilterDiscoverableProductsByRolePriceTextHierarchyAndDelivery()
    {
        using var noRole = await SignInAsync("dan", "Dan");
        Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync(Path)).StatusCode);
        await PrepareAsync();
        var customer = Assert.Single(await SearchAsync(Carol));
        Assert.Equal(12.30m, customer.GetProperty("unitPrice").GetDecimal());
        Assert.False(customer.TryGetProperty("tiers", out _));
        Assert.False(customer.TryGetProperty("contactEmail", out _));
        Assert.Single(await SearchAsync(Carol, "min=12.30&max=12.30&sort=highest"));
        Assert.Empty(await SearchAsync(Carol, "max=12.29"));
        var all = await SearchAsync(Bob, "sort=price");
        Assert.Equal(2, all.Length);
        Assert.Equal(7m, all[0].GetProperty("unitPrice").GetDecimal());
        Assert.Equal("Out of stock", all[1].GetProperty("stockStatus").GetString());
        string filters = $"q=Glen%20outdoors%20seasonal%20Roots%20Carrots&category={_root}&min=7&max=7&seller=Wholesaler&moq=5&county=Cork&stock=available";
        Assert.Single(await SearchAsync(Bob, filters));
        Assert.Empty(await SearchAsync(Carol, filters));
        Assert.Empty(await SearchAsync(Bob, "q=Carrots&county=Antrim"));
        Assert.Empty(await SearchAsync(Bob, "q=Carrots&moq=4"));
        Assert.Empty(await SearchAsync(Bob, "rating=1"));
        Assert.Empty(await SearchAsync(Bob, "q=%25"));
        using var invalid = await Bob.GetAsync($"{Path}?min=4&max=3&stock=low&rating=6");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var errors = (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Contains("minimum price", errors.GetProperty("min")[0].GetString());
        Assert.Contains("maximum price", errors.GetProperty("max")[0].GetString());
        Assert.Contains("In stock", errors.GetProperty("stock")[0].GetString());
        Assert.Contains("1 to 5", errors.GetProperty("rating")[0].GetString());
        string url = $"{Path}/{_item}/images/{_image}";
        using var image = await Carol.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal($"\"{_image:N}\"", image.Headers.ETag?.Tag);
        Assert.True(image.Headers.CacheControl?.Private);
        Assert.Equal(TimeSpan.FromDays(1), image.Headers.CacheControl?.MaxAge);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, url);
        conditional.Headers.IfNoneMatch.Add(image.Headers.ETag!);
        using var unchanged = await Carol.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Equal(image.Headers.ETag, unchanged.Headers.ETag);
        Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync());
        await WithAsync<CatalogueDbContext, int>(db => db.Products.Where(p => p.Id == _item)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.State, ProductState.Paused)));
        Assert.Empty(await SearchAsync(Carol));
        using var paused = new HttpRequestMessage(HttpMethod.Get, url);
        paused.Headers.IfNoneMatch.Add(image.Headers.ETag!);
        using var hidden = await Carol.SendAsync(paused);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Null(hidden.Headers.ETag);
        Assert.Null(hidden.Headers.CacheControl);
        await WithAsync<CommerceDbContext, int>(db => db.Businesses.Where(b => b.Id == _business)
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.IsComplete, false)));
        Assert.Empty(await SearchAsync(Bob));
    }
}
