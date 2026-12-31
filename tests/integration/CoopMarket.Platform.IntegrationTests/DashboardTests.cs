using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;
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
        Clock.AdjustTime(Clock.GetUtcNow().AddDays(2));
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
    public async Task Should_ListEachWaitingOrderOnce_And_CountThoseThatDoNotFit()
    {
        List<Guid> orders = [];
        for (int i = 0; i < 12; i++)
        {
            orders.Add(await OrderAsync(Parsnips, 1));
            Clock.Advance(TimeSpan.FromMinutes(1));
        }
        await SendAsync(Alice, orders[0]);
        await SendAsync(Alice, orders[1]);
        Assert.Equal(HttpStatusCode.NoContent, await MoveAsync(Alice, orders[1], new { status = "Delivered" }));
        Clock.Advance(TimeSpan.FromDays(2));
        await WithAsync<CoopMarket.Api.Modules.Ordering.LatePayments, int>(async payments =>
        {
            await payments.CheckAsync(CancellationToken.None);
            return 0;
        });
        // All are late, and the second could also be confirmed. A dispute stops the first from being late.
        foreach (HttpClient client in new[] { Bob, Alice })
        {
            using HttpResponseMessage response = await client.PutAsJsonAsync(
                $"{OrdersPath}/{orders[0]}/dispute/messages/{Guid.NewGuid()}", new { text = "One box is missing" });
            response.EnsureSuccessStatusCode();
            Clock.Advance(TimeSpan.FromMinutes(1));
        }

        JsonElement shown = await ReadAsync(Bob, Purchases, "Retailer");
        Assert.Equal(orders.Skip(1).Take(10).Select(order => ("Pay", order)), Pending(shown));
        Assert.Equal(orders.Count, shown.GetProperty("pendingCount").GetInt32());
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
        Assert.Empty(initial.GetProperty("frequentCategories").EnumerateArray());
        Assert.NotEmpty(initial.GetProperty("categories").EnumerateArray());
        Assert.NotEmpty(initial.GetProperty("picks").EnumerateArray());
        JsonElement bakery = Assert.Single(initial.GetProperty("retailers").EnumerateArray());
        Assert.Equal(Bakery, bakery.GetProperty("id").GetGuid());
        Assert.True(bakery.GetProperty("products").GetInt32() >= 1);

        Guid order = await OrderAsync(Bread, 1, Bakery);
        await SendAsync(Carol, order);

        JsonElement afterOrder = await ReadAsync(Bob, CustomerDashboard, "Customer");
        Assert.Equal(1, afterOrder.GetProperty("orderCount").GetInt32());
        JsonElement bought = Assert.Single(afterOrder.GetProperty("frequentCategories").EnumerateArray());
        Assert.Equal("Food", bought.GetProperty("name").GetString());
        JsonElement purchases = afterOrder.GetProperty("purchases");
        Assert.Equal(0, purchases.GetProperty("pendingCount").GetInt32());
        Assert.Equal(order, purchases.GetProperty("onItsWay").GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Should_ShowOnlyLocalVisibleOffersAtTheCustomerPrice()
    {
        const string news = $"{OrdersPath}/customer-news";
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(AsAsync(Bob, "Retailer", news)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(AsAsync(Bob, "Customer", news + "?page=0")));
        Assert.Empty((await ReadAsync(Bob, news)).GetProperty("items").EnumerateArray());
        await SetAreaAsync(Bob, "Galway");
        Assert.Empty((await ReadAsync(Bob, CustomerDashboard)).GetProperty("news").EnumerateArray());

        DateOnly today = CoopMarket.Api.Places.Ireland.Today(Clock);
        await ChangeProductAsync(Carrots, product =>
        {
            product.SalePrice = 8;
            product.SaleFrom = today;
            product.SaleUntil = today;
        });
        await ChangeProductAsync(Parsnips, product => product.Available = 0);
        await SetAreaAsync(Bob, "Tralee, Co. Kerry");
        JsonElement sale = Assert.Single((await ReadAsync(Bob, news)).GetProperty("items").EnumerateArray());
        Assert.Equal(Carrots, sale.GetProperty("id").GetGuid());
        Assert.Equal(9.84m, sale.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(Today, sale.GetProperty("saleUntil").GetString());

        await SetAreaAsync(Bob, "Cork");
        await DeliverAsync(Bakery, collection: true);
        JsonElement preview = (await ReadAsync(Bob, CustomerDashboard)).GetProperty("news");
        Assert.Equal([Carrots, Bread], Ids(preview));
        Assert.Equal(preview.GetRawText(), (await ReadAsync(Bob, news)).GetProperty("items").GetRawText());

        await WithAsync<CommerceDbContext, int>(async db =>
        {
            (await db.Businesses.FindAsync(Farm))!.IsHidden = true;
            return await db.SaveChangesAsync();
        });
        Assert.Equal([Bread], Ids((await ReadAsync(Bob, news)).GetProperty("items")));
    }

    [Fact]
    public async Task Should_PageTheWholeFeedInTheSameOrderAsItsPreview()
    {
        const string news = $"{OrdersPath}/customer-news";
        await SetAreaAsync(Bob, "Cobh, Co. Cork");
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Guid category = (await db.Products.FindAsync(Bread))!.CategoryId;
            for (int i = 0; i < 18; i++)
            {
                db.Products.Add(new Product
                {
                    Id = Guid.NewGuid(), BusinessId = Bakery, SellerRole = CommerceRole.Retailer, CategoryId = category,
                    Name = $"Loaf {i}", Sku = $"L{i}", Unit = "loaf", Description = "Bread", MinimumOrderQuantity = 1,
                    Available = 2, UnitPrice = 3, State = ProductState.Active, CreatedAtUtc = Clock.GetUtcNow(),
                    PublishedAtUtc = Clock.GetUtcNow(), Images = { new ProductImage { Id = Guid.NewGuid(), Content = [1] } }
                });
            }
            return await db.SaveChangesAsync();
        });

        JsonElement preview = (await ReadAsync(Bob, CustomerDashboard, "Customer")).GetProperty("news");
        JsonElement first = await ReadAsync(Bob, news);
        JsonElement second = await ReadAsync(Bob, news + "?page=2");
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.False(second.GetProperty("hasMore").GetBoolean());
        Assert.Equal(6, preview.GetArrayLength());
        Assert.Equal(Ids(preview), Ids(first.GetProperty("items")).Take(6));
        Assert.Equal(21, Ids(first.GetProperty("items")).Union(Ids(second.GetProperty("items"))).Count());
    }

    [Fact]
    public async Task Should_RankOnlyVisitedCategoriesForTheActiveBuyerAndRole()
    {
        Guid[] ids = await AddCategoriesAsync(9);
        JsonElement first = await ReadAsync(Bob, CustomerDashboard, "Customer");
        Assert.Empty(first.GetProperty("frequentCategories").EnumerateArray());
        Assert.Equal(10, first.GetProperty("categories").GetArrayLength());

        const string search = "/api/v1/catalogue/products?category=";
        await ReadAsync(Bob, search + ids[0]);
        await ReadAsync(Bob, search + ids[1]);
        await ReadAsync(Bob, search + ids[1]);
        await ReadAsync(Bob, search + ids[2] + "&number=2");
        await ReadAsync(Bob, search + Guid.NewGuid());
        JsonElement returning = await ReadAsync(Bob, CustomerDashboard);
        Assert.Equal([ids[1], ids[0]], Ids(returning.GetProperty("frequentCategories")));

        foreach (Guid id in ids.Skip(2).Take(4))
            await ReadAsync(Bob, search + id);
        Assert.Equal([ids[1], ids[0], ids[2], ids[3], ids[4]],
            Ids((await ReadAsync(Bob, CustomerDashboard)).GetProperty("frequentCategories")));
        Assert.Empty((await ReadAsync(Alice, CustomerDashboard, "Customer")).GetProperty("frequentCategories").EnumerateArray());

        Assert.Empty((await ReadAsync(Bob, Wholesalers, "Retailer")).GetProperty("frequentCategories").EnumerateArray());
        await ReadAsync(Bob, search + ids[3]);
        Assert.Equal([ids[3]], Ids((await ReadAsync(Bob, Wholesalers)).GetProperty("frequentCategories")));

        Guid bob = await MemberIdAsync(Bob);
        string exported = await ExportAsync<CatalogueData>(bob, "categoryVisits");
        Assert.Contains(ids[3].ToString(), exported);
        Assert.DoesNotContain(ids[8].ToString(), exported);
        await WithAsync<ICatalogueDirectory, int>(async catalogue =>
        {
            await catalogue.EraseAsync(bob, CancellationToken.None);
            return 0;
        });
        Assert.Equal("[]", await ExportAsync<CatalogueData>(bob, "categoryVisits"));
    }

    [Fact]
    public async Task Should_ExposeOnlyVisibleChildrenAndCountHomepageVisitsForEachBuyerRole()
    {
        Guid root = Guid.NewGuid(), branch = Guid.NewGuid(), leaf = Guid.NewGuid(), hidden = Guid.NewGuid();
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            db.Categories.AddRange(
                new Category { Id = root, Name = "Produce" },
                new Category { Id = branch, ParentId = root, Name = "Vegetables" },
                new Category { Id = leaf, ParentId = branch, Name = "Roots" },
                new Category { Id = hidden, ParentId = branch, Name = "Greens" });
            (await db.Products.FindAsync(Carrots))!.CategoryId = leaf;
            Product other = (await db.Products.FindAsync(Parsnips))!;
            other.CategoryId = hidden;
            other.State = ProductState.Draft;
            return await db.SaveChangesAsync();
        });

        static string Visit(Guid id) => $"/api/v1/catalogue/categories/{id}/visits";
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.PostAsync(Visit(root), null)));
        foreach ((string role, string dashboard) in new[] { ("Customer", CustomerDashboard), ("Retailer", Wholesalers) })
        {
            JsonElement data = await ReadAsync(Bob, dashboard, role);
            Assert.Contains(root, Ids(data.GetProperty("categories")));
            var branches = data.GetProperty("branches").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
            Assert.Equal(2, branches.Count);
            Assert.Equal([branch], Ids(branches[root].GetProperty("children")));
            Assert.Equal([leaf], Ids(branches[branch].GetProperty("children")));
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Bob.PostAsync(Visit(hidden), null)));
            Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync(Visit(branch), null)));
            Assert.Equal([branch], Ids((await ReadAsync(Bob, dashboard)).GetProperty("frequentCategories")));
            JsonElement search = await ReadAsync(Alice, "/api/v1/catalogue/products", "Wholesaler");
            var popular = search.GetProperty("categories").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == root);
            Assert.Equal(1, popular.GetProperty("popularityRank").GetInt32());
        }
    }

    [Fact]
    public async Task Should_PinPreviousVisibleSellersAndCombineSellerChoicesWithOtherFilters()
    {
        const string search = "/api/v1/catalogue/products";
        JsonElement first = await ReadAsync(Bob, search, "Customer");
        Assert.Equal([Farm, Bakery], Ids(first.GetProperty("sellers")));
        Assert.All(first.GetProperty("sellers").EnumerateArray(), s => Assert.False(s.GetProperty("previous").GetBoolean()));

        await OrderAsync(Bread, 1, Bakery);
        JsonElement filtered = await ReadAsync(Bob, $"{search}?business={Bakery}", "Customer");
        Assert.Equal([Bakery, Farm], Ids(filtered.GetProperty("sellers")));
        Assert.True(filtered.GetProperty("sellers")[0].GetProperty("previous").GetBoolean());
        Assert.Equal([Bread], Ids(filtered.GetProperty("products")));
        JsonElement both = await ReadAsync(Bob, $"{search}?business={Bakery}&business={Farm}&moq=1");
        Assert.Equal(new[] { Bread, Parsnips }.Order(), Ids(both.GetProperty("products")).Order());
        Assert.Equal([Farm, Bakery], Ids((await ReadAsync(Bob, search, "Retailer")).GetProperty("sellers")));

        await WithAsync<CommerceDbContext, int>(async db =>
        {
            (await db.Businesses.FindAsync(Bakery))!.IsHidden = true;
            return await db.SaveChangesAsync();
        });
        JsonElement gone = await ReadAsync(Bob, $"{search}?business={Bakery}", "Customer");
        Assert.Equal([Farm], Ids(gone.GetProperty("sellers")));
        Assert.Empty(gone.GetProperty("products").EnumerateArray());
    }

    private Task<Guid[]> AddCategoriesAsync(int count) =>
        WithAsync<CatalogueDbContext, Guid[]>(async db =>
        {
            Guid[] ids = [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];
            for (int i = 0; i < ids.Length; i++)
            {
                db.Products.Add(new Product
                {
                    Id = Guid.NewGuid(), BusinessId = Farm, SellerRole = CommerceRole.Wholesaler,
                    Category = new Category { Id = ids[i], Name = $"Category {i}" },
                    Name = $"Item {i}", Sku = $"I{i}", Description = "Item", Unit = "box", MinimumOrderQuantity = 1,
                    Available = 2, UnitPrice = 3, State = ProductState.Active, CreatedAtUtc = Clock.GetUtcNow(),
                    PublishedAtUtc = Clock.GetUtcNow(), Images = { new ProductImage { Id = Guid.NewGuid(), Content = [1] } }
                });
            }
            await db.SaveChangesAsync();
            return ids;
        });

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
