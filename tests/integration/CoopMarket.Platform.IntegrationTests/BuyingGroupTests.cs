using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class BuyingGroupTests(SqlServerFixture sqlServer) : OrderTests(sqlServer)
{
    private const string Groups = "/api/v1/buying-groups";
    private DateOnly Today => Ireland.Today(Clock);

    [Fact]
    public async Task Should_RequireCustomerValidFocusSizeAndIrishDeadline()
    {
        object Input(int size, int days) => new
        {
            name = "Market box", productId = Carrots, targetSize = size, scope = "Cork", deadline = Today.AddDays(days)
        };
        SwitchTo(Bob, "Retailer");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Bob.PostAsJsonAsync(Groups, Input(2, 3))));
        SwitchTo(Bob, "Customer");
        foreach (var (size, days) in new[] { (1, 3), (2, 2), (2, 91) })
        {
            using var invalid = await Bob.PostAsJsonAsync(Groups, Input(size, days));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Contains(size == 1 ? "targetSize" : "deadline", await invalid.Content.ReadAsStringAsync());
        }
        using var missing = await Bob.PostAsJsonAsync(Groups, new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var errors = (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (string field in new[] { "name", "focus", "targetSize", "scope", "deadline" })
            Assert.True(errors.TryGetProperty(field, out _));

        Guid first = await CreateAsync(Bob, Input(2, 3));
        Guid second = await CreateAsync(Bob, Input(3, 90));
        Assert.NotEqual(first, second);
        JsonElement group = (await Bob.GetFromJsonAsync<JsonElement>($"{Groups}/{first}")).GetProperty("group");
        Assert.Equal("Carrots", group.GetProperty("focus").GetString());
        Assert.Equal("Forming", group.GetProperty("status").GetString());
        Assert.Equal(1, group.GetProperty("memberCount").GetInt32());
        Assert.True(group.GetProperty("isOrganiser").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await PreferAsync(Bob, first, Bread));
        await ChangeProductAsync(Carrots, p => p.State = ProductState.Draft);
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(Bob.PostAsJsonAsync(Groups, Input(2, 4))));
    }

    [Fact]
    public async Task Should_KeepPreferencesPrivateWithinTheChosenCategoryAndWhileForming()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid category = await WithAsync<CatalogueDbContext, Guid>(async db =>
        {
            Product product = (await db.Products.FindAsync(Bread))!;
            var bakery = new Category { Id = Guid.NewGuid(), Name = "Bakery" };
            db.Categories.Add(bakery);
            product.CategoryId = bakery.Id;
            await db.SaveChangesAsync();
            return product.CategoryId;
        });
        Guid id = await CreateAsync(Bob, new
        {
            name = "Bread club", categoryId = category, targetSize = 3, scope = "Nationwide", deadline = Today.AddDays(10)
        });
        string path = $"{Groups}/{id}";
        Assert.Equal(HttpStatusCode.Forbidden, await PreferAsync(Alice, id, Bread));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "BuyingGroupJoined");
        Assert.Equal(HttpStatusCode.BadRequest, await PreferAsync(Alice, id, Carrots));
        Assert.Equal(HttpStatusCode.NoContent, await PreferAsync(Alice, id, Bread));
        Assert.Equal(HttpStatusCode.NoContent, await PreferAsync(Alice, id, Bread));
        var details = await Alice.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(Bread, Assert.Single(details.GetProperty("preferredProducts").EnumerateArray()).GetGuid());
        Assert.Empty((await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("preferredProducts").EnumerateArray());
        Guid alice = await MemberIdAsync(Alice);
        Assert.Contains(Bread.ToString(), await ExportAsync<CatalogueData>(alice, "buyingGroups"));
        Assert.Equal(HttpStatusCode.NoContent, await PreferAsync(Alice, id, Bread, false));
        Clock.Advance(TimeSpan.FromDays(11));
        Assert.Equal(HttpStatusCode.Conflict, await PreferAsync(Alice, id, Bread));
    }

    [Fact]
    public async Task Should_ConfirmOnlyTheCustomerWhoWinsTheLastPlace()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid id = await CreateAsync(Bob, new
        {
            name = "Market box", productId = Carrots, targetSize = 2, scope = "Cork", deadline = Today.AddDays(3)
        });
        string path = $"{Groups}/{id}";
        SwitchTo(Carol, "Retailer");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Carol.PostAsync($"{path}/join", null)));
        await ChooseRolesAsync(Carol, "Retailer", "Customer");
        SwitchTo(Carol, "Customer");
        HttpClient[] buyers = [Alice, Carol];
        var results = await Task.WhenAll(buyers.Select(buyer => StatusOfAsync(buyer.PostAsync($"{path}/join", null))));
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], results.Order());
        for (int i = 0; i < buyers.Length; i++)
        {
            bool joined = results[i] == HttpStatusCode.NoContent;
            var group = (await buyers[i].GetFromJsonAsync<JsonElement>(path)).GetProperty("group");
            Assert.Equal(joined, group.GetProperty("isMember").GetBoolean());
            Assert.Equal("Negotiating", group.GetProperty("status").GetString());
            Assert.Equal(2, group.GetProperty("memberCount").GetInt32());
            var confirmations = (await AlertsAsync(buyers[i])).Select(Read).Where(a => a.Item1 == "BuyingGroupJoined");
            if (joined)
                Assert.Equal(("BuyingGroupJoined", id, "Market box", null), Assert.Single(confirmations));
            else
                Assert.Empty(confirmations);
        }
    }

    [Fact]
    public async Task Should_KeepHistoryPrivateAndAllowPostingOnlyWhileActive()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid id = await CreateAsync(Bob, new
        {
            name = "Market box", productId = Carrots, targetSize = 2, scope = "Cork", deadline = Today.AddDays(3)
        });
        string path = $"{Groups}/{id}";
        Task<HttpStatusCode> Post(HttpClient client, string text) =>
            StatusOfAsync(client.PostAsJsonAsync($"{path}/messages", new { text }));
        async Task<JsonElement> Feed(string query = "") =>
            (await Alice.GetFromJsonAsync<JsonElement>(path + query)).GetProperty("feed");

        Assert.Equal(HttpStatusCode.Forbidden, await Post(Alice, "Hello"));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Bob, "  "));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Bob, new string('a', 2001)));
        for (int i = 0; i < 25; i++)
            Assert.Equal(HttpStatusCode.NoContent, await Post(Bob, $"Note {i}"));
        Assert.Equal(JsonValueKind.Null, (await Feed()).ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));
        var page = await Feed();
        var posts = page.GetProperty("posts");
        Assert.Equal(25, posts.GetArrayLength());
        Assert.True(posts[0].GetProperty("isSystem").GetBoolean());
        Assert.Contains("target", posts[0].GetProperty("text").GetString());
        Assert.True(posts[1].GetProperty("isOrganiser").GetBoolean());
        var author = posts[1].GetProperty("author");
        Assert.Equal(["firstName", "memberSince"], author.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Bobby", author.GetProperty("firstName").GetString());
        Assert.False(posts[1].TryGetProperty("authorId", out _));
        Assert.Equal(HttpStatusCode.NoContent, await Post(Alice, "Thank you"));
        var older = await Feed("?before=" + page.GetProperty("olderThan").GetInt64());
        Assert.Equal("Note 0", older.GetProperty("posts")[0].GetProperty("text").GetString());
        Assert.True(older.GetProperty("posts")[1].GetProperty("isSystem").GetBoolean());
        Assert.Equal(JsonValueKind.Null, older.GetProperty("olderThan").ValueKind);

        foreach (var status in new[] { BuyingGroupStatus.Committed, BuyingGroupStatus.Completed, BuyingGroupStatus.Expired })
        {
            await WithAsync<CatalogueDbContext, int>(async db =>
            {
                (await db.BuyingGroups.FindAsync(id))!.Status = status;
                return await db.SaveChangesAsync();
            });
            Assert.Equal(status == BuyingGroupStatus.Committed ? HttpStatusCode.NoContent : HttpStatusCode.Conflict,
                await Post(Alice, status.ToString()));
            Assert.Equal("Committed", (await Feed()).GetProperty("posts")[0].GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task Should_CloseRecruitmentWhenTheLastMemberJoins()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid id = await CreateAsync(Bob, new
        {
            name = "Market box", productId = Carrots, targetSize = 2, scope = "Cork", deadline = Today.AddDays(3)
        });
        string path = $"{Groups}/{id}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));
        var group = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("group");
        Assert.Equal("Negotiating", group.GetProperty("status").GetString());
        Assert.Equal(2, group.GetProperty("memberCount").GetInt32());
        Assert.Empty((await Alice.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("items").EnumerateArray());
        Assert.Single((await Alice.GetFromJsonAsync<JsonElement>(Groups + "?mine=true")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Should_SuggestOnlyOpenRelevantGroupsAndShowOnlyMyPendingActions()
    {
        const string home = "/api/v1/orders/customer-dashboard";
        SwitchTo(Alice, "Customer");
        SwitchTo(Bob, "Customer");
        await SetAreaAsync(Bob, "Cork");
        Task<Guid> StartAsync(string scope, int days, Guid product) => CreateAsync(Alice, new
        {
            name = $"Order {scope} {days}", productId = product, targetSize = 3, scope, deadline = Today.AddDays(days)
        });
        Guid local = await StartAsync("Cork", 7, Bread);
        Guid national = await StartAsync("Nationwide", 4, Carrots);
        await StartAsync("Kerry", 5, Carrots);
        Guid joined = await StartAsync("Cork", 6, Carrots);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Groups}/{joined}/join", null)));
        Guid bob = await MemberIdAsync(Bob);
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Guid food = (await db.Products.FindAsync(Carrots))!.CategoryId;
            db.CategoryVisits.Add(new CategoryVisit { MemberId = bob, Role = CommerceRole.Customer, CategoryId = food, County = "Cork", Visits = 3 });
            var membership = (await db.BuyingGroupMembers.FindAsync(joined, bob))!;
            membership.PendingAction = BuyingGroupAction.Confirm;
            membership.ActionDueOn = Today.AddDays(1);
            (await db.BuyingGroups.FindAsync(joined))!.Status = BuyingGroupStatus.Negotiating;
            return await db.SaveChangesAsync();
        });

        JsonElement dashboard = (await Bob.GetFromJsonAsync<JsonElement>(home)).GetProperty("buyingGroups");
        Assert.Equal([local, national], dashboard.GetProperty("suggested").EnumerateArray().Select(g => g.GetProperty("id").GetGuid()));
        Assert.Equal(1, dashboard.GetProperty("pendingCount").GetInt32());
        var action = Assert.Single(dashboard.GetProperty("pending").EnumerateArray());
        Assert.Equal(joined, action.GetProperty("id").GetGuid());
        Assert.Equal("Confirm", action.GetProperty("action").GetString());
        var organiser = (await Alice.GetFromJsonAsync<JsonElement>(home)).GetProperty("buyingGroups");
        Assert.Empty(organiser.GetProperty("pending").EnumerateArray());
        Assert.Empty(organiser.GetProperty("suggested").EnumerateArray());

        await ChangeProductAsync(Bread, p => p.State = ProductState.Paused);
        Clock.Advance(TimeSpan.FromDays(5));
        dashboard = (await Bob.GetFromJsonAsync<JsonElement>(home)).GetProperty("buyingGroups");
        Assert.Empty(dashboard.GetProperty("suggested").EnumerateArray());
    }

    private static async Task<Guid> CreateAsync(HttpClient client, object input)
    {
        using var response = await client.PostAsJsonAsync(Groups, input);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpStatusCode> PreferAsync(HttpClient client, Guid id, Guid product, bool preferred = true) =>
        StatusOfAsync(client.PutAsync($"{Groups}/{id}/preferences/{product}?preferred={preferred}", null));

    [Fact]
    public async Task Should_DispatchBulkRequestToListingSellerAndActiveSubcategorySellersOnly()
    {
        await ChooseRolesAsync(Bob, "Retailer", "Customer");
        Guid bobBusiness = await OpenBusinessAsync(Bob, "Root veg co");
        using var rootSeller = await SignInAsync("dave", "Dave");
        await ChooseRolesAsync(rootSeller, "Wholesaler", "Customer");
        Guid incompleteBusiness = await OpenBusinessWithIncompleteProfileAsync(rootSeller);

        var (rootVeg, bakeryCat, pausedSellerProduct) = await WithAsync<CatalogueDbContext, (Guid, Guid, Guid)>(async db =>
        {
            Product carrots = (await db.Products.FindAsync(Carrots))!;
            Product bread = (await db.Products.FindAsync(Bread))!;
            var root = new Category { Id = Guid.NewGuid(), ParentId = carrots.CategoryId, Name = "Root Vegetables" };
            var bakery = new Category { Id = Guid.NewGuid(), ParentId = carrots.CategoryId, Name = "Bakery Sub" };
            db.Categories.AddRange(root, bakery);
            carrots.CategoryId = root.Id;
            bread.CategoryId = bakery.Id;

            Product peerCarrots = new()
            {
                Id = Guid.NewGuid(), BusinessId = bobBusiness, SellerRole = CommerceRole.Retailer, CategoryId = root.Id,
                Name = "Organic Carrots", Description = "Fresh", Sku = "ORG-CAR", Unit = "box", MinimumOrderQuantity = 1,
                Available = 20, UnitPrice = 9m, VatRate = 0m, State = ProductState.Active,
                CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow()
            };
            peerCarrots.Images.Add(new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] });

            Product incompleteCarrots = new()
            {
                Id = Guid.NewGuid(), BusinessId = incompleteBusiness, SellerRole = CommerceRole.Wholesaler, CategoryId = root.Id,
                Name = "Incomplete Carrots", Description = "Fresh", Sku = "INC-CAR", Unit = "box", MinimumOrderQuantity = 1,
                Available = 20, UnitPrice = 8m, VatRate = 0m, State = ProductState.Active,
                CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow()
            };
            incompleteCarrots.Images.Add(new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] });

            Product pausedCarrots = new()
            {
                Id = Guid.NewGuid(), BusinessId = Bakery, SellerRole = CommerceRole.Retailer, CategoryId = root.Id,
                Name = "Paused Carrots", Description = "Fresh", Sku = "PAU-CAR", Unit = "box", MinimumOrderQuantity = 1,
                Available = 20, UnitPrice = 7m, VatRate = 0m, State = ProductState.Paused,
                CreatedAtUtc = Clock.GetUtcNow()
            };
            pausedCarrots.Images.Add(new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] });

            db.Products.AddRange(peerCarrots, incompleteCarrots, pausedCarrots);
            await db.SaveChangesAsync();
            return (root.Id, bakery.Id, pausedCarrots.Id);
        });

        Assert.NotEqual(rootVeg, bakeryCat);
        Assert.NotEqual(Guid.Empty, pausedSellerProduct);

        SwitchTo(Bob, "Customer");
        using var eve = await SignInAsync("eve", "Eve");
        await ChooseRolesAsync(eve, "Customer");
        SwitchTo(eve, "Customer");

        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Carrot club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(5), targetPrice = 6.50m, quantity = 3
        });

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(eve.PostAsync($"{Groups}/{groupId}/join?quantity=2", null)));

        var details = await Bob.GetFromJsonAsync<JsonElement>($"{Groups}/{groupId}");
        var request = details.GetProperty("bulkRequest");
        Assert.Equal(5, request.GetProperty("combinedQuantity").GetInt32());
        Assert.Equal(2, request.GetProperty("memberCount").GetInt32());
        Assert.Equal("Cork", request.GetProperty("scope").GetString());
        Assert.Equal(6.50m, request.GetProperty("targetPrice").GetDecimal());
        Assert.Equal(Today.AddDays(7).ToString("yyyy-MM-dd"), request.GetProperty("responseDeadline").GetString());
        Assert.Equal(2, request.GetProperty("targetedSellerCount").GetInt32());
        Assert.Equal(2, request.GetProperty("pendingSellerCount").GetInt32());

        Guid requestId = request.GetProperty("id").GetGuid();
        var targets = (await WithAsync<CatalogueDbContext, Guid[]>(db =>
            db.BulkPurchaseRequestTargets.AsNoTracking()
                .Where(t => t.RequestId == requestId)
                .Select(t => t.BusinessId)
                .ToArrayAsync())).Order();
        Assert.Equal(new[] { Farm, bobBusiness }.Order(), targets);

        SwitchTo(Alice, "Wholesaler");
        var aliceRequests = (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-requests"))
            .GetProperty("items");
        var aliceItem = Assert.Single(aliceRequests.EnumerateArray());
        Assert.Equal(requestId, aliceItem.GetProperty("requestId").GetGuid());
        Assert.Equal(5, aliceItem.GetProperty("combinedQuantity").GetInt32());
        Assert.Equal("Pending", aliceItem.GetProperty("status").GetString());
        Assert.Contains(await AlertsAsync(Alice), a => Read(a) == ("BulkPurchaseRequestReceived", requestId, "Carrot club", null));

        SwitchTo(Bob, "Retailer");
        var bobRequests = (await Bob.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-requests"))
            .GetProperty("items");
        Assert.Single(bobRequests.EnumerateArray());

        SwitchTo(Carol, "Retailer");
        var carolRequests = (await Carol.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-requests"))
            .GetProperty("items");
        Assert.Empty(carolRequests.EnumerateArray());
        Assert.DoesNotContain(await AlertsAsync(Carol), a => Read(a).Item1 == "BulkPurchaseRequestReceived");

        SwitchTo(rootSeller, "Wholesaler");
        Assert.DoesNotContain(await AlertsAsync(rootSeller), a => Read(a).Item1 == "BulkPurchaseRequestReceived");

        SwitchTo(Bob, "Customer");
        var feed = details.GetProperty("feed").GetProperty("posts");
        Assert.True(feed[0].GetProperty("isSystem").GetBoolean());
        Assert.Contains("bulk purchase request", feed[0].GetProperty("text").GetString());
        Assert.Contains("5 units", feed[0].GetProperty("text").GetString());
        Assert.Contains("Carrot club", await ExportAsync<CatalogueData>(await MemberIdAsync(Alice), "groupRequests"));
    }

    [Fact]
    public async Task Should_TargetAllProfileCompleteActiveSellersForCategoryGroup()
    {
        using var incomplete = await SignInAsync("frank", "Frank");
        await ChooseRolesAsync(incomplete, "Wholesaler");
        Guid incompleteBusiness = await OpenBusinessWithIncompleteProfileAsync(incomplete);

        Guid parentCategory = await WithAsync<CatalogueDbContext, Guid>(async db =>
        {
            Product carrots = (await db.Products.FindAsync(Carrots))!;
            Product bread = (await db.Products.FindAsync(Bread))!;
            Guid parentId = carrots.CategoryId;
            var veg = new Category { Id = Guid.NewGuid(), ParentId = parentId, Name = "Vegetables" };
            var baked = new Category { Id = Guid.NewGuid(), ParentId = parentId, Name = "Baked Goods" };
            db.Categories.AddRange(veg, baked);
            carrots.CategoryId = veg.Id;
            bread.CategoryId = baked.Id;
            db.Products.Add(new Product
            {
                Id = Guid.NewGuid(), BusinessId = incompleteBusiness, SellerRole = CommerceRole.Wholesaler,
                CategoryId = veg.Id, Name = "Draft Veg", Description = "Fresh", Sku = "INC-VEG", Unit = "box",
                MinimumOrderQuantity = 1, Available = 10, UnitPrice = 5m, VatRate = 0m, State = ProductState.Active,
                CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow(),
                Images = { new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] } }
            });
            await db.SaveChangesAsync();
            return parentId;
        });

        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Food collective", categoryId = parentCategory, targetSize = 2, scope = "Nationwide",
            deadline = Today.AddDays(10)
        });
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{Groups}/{groupId}/join", null)));

        var request = (await Bob.GetFromJsonAsync<JsonElement>($"{Groups}/{groupId}")).GetProperty("bulkRequest");
        Guid requestId = request.GetProperty("id").GetGuid();
        var targets = (await WithAsync<CatalogueDbContext, Guid[]>(db =>
            db.BulkPurchaseRequestTargets.AsNoTracking()
                .Where(t => t.RequestId == requestId)
                .Select(t => t.BusinessId)
                .ToArrayAsync())).Order();
        Assert.Equal(new[] { Farm, Bakery }.Order(), targets);
    }

    [Fact]
    public async Task Should_RequireConfirmationAndTwoMembersForEarlyBulkRequest()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Early club", productId = Carrots, targetSize = 4, scope = "Cork", deadline = Today.AddDays(14)
        });
        string path = $"{Groups}/{groupId}";

        Assert.Equal(HttpStatusCode.Conflict,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/bulk-request", new { confirmed = true })));

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join?quantity=4", null)));

        Assert.Equal(HttpStatusCode.Forbidden,
            await StatusOfAsync(Alice.PostAsJsonAsync($"{path}/bulk-request", new { confirmed = true })));
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/bulk-request", new { confirmed = false })));
        Assert.Equal(HttpStatusCode.NoContent,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/bulk-request", new { confirmed = true, targetPrice = 7.25m })));
        Assert.Equal(HttpStatusCode.Conflict,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/bulk-request", new { confirmed = true })));

        var details = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Negotiating", details.GetProperty("group").GetProperty("status").GetString());
        var request = details.GetProperty("bulkRequest");
        Assert.Equal(5, request.GetProperty("combinedQuantity").GetInt32());
        Assert.Equal(2, request.GetProperty("memberCount").GetInt32());
        Assert.Equal(7.25m, request.GetProperty("targetPrice").GetDecimal());
        Assert.Contains("early", details.GetProperty("feed").GetProperty("posts")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Should_MarkNoResponseAndSupportNoOffersRecoveryAndDissolution()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Recovery club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), targetPrice = 6m
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));

        // Cannot dissolve during Negotiating until zero offers prompt is active.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Bob.PostAsync($"{path}/dissolve", null)));

        // On day 7 (deadline day itself) nothing expires yet.
        Clock.Advance(TimeSpan.FromDays(7));
        await CheckDeadlinesAsync();
        var onDeadline = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("bulkRequest");
        Assert.False(onDeadline.GetProperty("noOffersPrompted").GetBoolean());
        Assert.Equal(0, onDeadline.GetProperty("noResponseSellerCount").GetInt32());

        // Past deadline: concurrent checks must mark No Response and alert each member once.
        Clock.Advance(TimeSpan.FromDays(1));
        await Task.WhenAll(CheckDeadlinesAsync(), CheckDeadlinesAsync());
        var expired = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("bulkRequest");
        Assert.True(expired.GetProperty("noOffersPrompted").GetBoolean());
        Assert.True(expired.GetProperty("noResponseSellerCount").GetInt32() > 0);
        Assert.Equal(0, expired.GetProperty("pendingSellerCount").GetInt32());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "BulkPurchaseNoOffers");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "BulkPurchaseNoOffers");

        // 1. Extend deadline.
        Assert.Equal(HttpStatusCode.NoContent,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/bulk-request/reopen", new { extendDays = 5 })));
        var extended = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("bulkRequest");
        Assert.False(extended.GetProperty("noOffersPrompted").GetBoolean());
        Assert.Equal(Today.AddDays(5).ToString("yyyy-MM-dd"), extended.GetProperty("responseDeadline").GetString());
        Assert.Equal(0, extended.GetProperty("noResponseSellerCount").GetInt32());
        Assert.Equal(2, extended.GetProperty("round").GetInt32());

        // 2. Expire again and adjust target price.
        Clock.Advance(TimeSpan.FromDays(6));
        await CheckDeadlinesAsync();
        Assert.Equal(HttpStatusCode.NoContent,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/bulk-request/reopen", new { targetPrice = 8.50m })));
        var repriced = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("bulkRequest");
        Assert.False(repriced.GetProperty("noOffersPrompted").GetBoolean());
        Assert.Equal(8.50m, repriced.GetProperty("targetPrice").GetDecimal());
        Assert.Equal(Today.AddDays(7).ToString("yyyy-MM-dd"), repriced.GetProperty("responseDeadline").GetString());

        // 3. Expire again and dissolve.
        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.PostAsync($"{path}/dissolve", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{path}/dissolve", null)));
        var dissolved = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Dissolved", dissolved.GetProperty("group").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/messages", new { text = "After dissolve" })));
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "BuyingGroupDissolved");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "BuyingGroupDissolved");
    }

    [Fact]
    public async Task Should_NotPromptNoOffers_WhenAtLeastOneSellerResponded()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Partial club", productId = Carrots, targetSize = 2, scope = "Cork", deadline = Today.AddDays(10)
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));

        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            var target = await db.BulkPurchaseRequestTargets.FirstAsync(t => t.RequestId == requestId);
            target.Status = BulkPurchaseTargetStatus.Responded;
            return await db.SaveChangesAsync();
        });

        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();

        var request = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("bulkRequest");
        Assert.False(request.GetProperty("noOffersPrompted").GetBoolean());
        Assert.Equal(1, request.GetProperty("respondedSellerCount").GetInt32());
        Assert.Equal(request.GetProperty("targetedSellerCount").GetInt32() - 1,
            request.GetProperty("noResponseSellerCount").GetInt32());
        Assert.DoesNotContain(await AlertsAsync(Bob), a => Read(a).Item1 == "BulkPurchaseNoOffers");
    }

    [Fact]
    public async Task Should_LetSellerViewInventorySubmitReviseAndDeclineGroupRequests()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        await ChooseRolesAsync(Carol, "Retailer");
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Product carrots = (await db.Products.FindAsync(Carrots))!;
            db.Products.Add(new Product
            {
                Id = Guid.NewGuid(), BusinessId = Bakery, SellerRole = CommerceRole.Retailer,
                CategoryId = carrots.CategoryId, Name = "Shop Carrots", Description = "Fresh",
                Sku = "SHOP-CAR", Unit = "box", MinimumOrderQuantity = 1, Available = 12, Reserved = 2,
                UnitPrice = 9m, VatRate = 0m, State = ProductState.Active,
                CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow(),
                Images = { new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] } }
            });
            return await db.SaveChangesAsync();
        });

        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Offer club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), targetPrice = 7.50m, quantity = 6
        });
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{Groups}/{groupId}/join?quantity=4", null)));

        SwitchTo(Alice, "Wholesaler");
        var aliceQueue = (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-requests")).GetProperty("items");
        var aliceReq = Assert.Single(aliceQueue.EnumerateArray());
        Guid requestId = aliceReq.GetProperty("requestId").GetGuid();
        Assert.Equal(25, aliceReq.GetProperty("currentInventory").GetInt32());
        Assert.True(aliceReq.GetProperty("canRespond").GetBoolean());

        using var badOffer = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 7.00m, minQuantity = 10, maxQuantity = 5, deliveryTimeline = "3 days", expiryDate = Today.AddDays(10)
        });
        Assert.Equal(HttpStatusCode.BadRequest, badOffer.StatusCode);

        using var submitted = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 8.00m, minQuantity = 5, maxQuantity = 20, deliveryTimeline = "3 business days",
            expiryDate = Today.AddDays(14), notes = "Delivered chilled"
        });
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        Assert.Equal(1, (await submitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt32());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupOfferReceived");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "GroupOfferReceived");

        using var revised = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 7.25m, minQuantity = 5, maxQuantity = 25, deliveryTimeline = "2 business days",
            expiryDate = Today.AddDays(14), notes = "Revised best price"
        });
        Assert.Equal(HttpStatusCode.OK, revised.StatusCode);
        Assert.Equal(2, (await revised.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetInt32());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupOfferRevised");

        SwitchTo(Bob, "Customer");
        var details = await Bob.GetFromJsonAsync<JsonElement>($"{Groups}/{groupId}");
        var offer = Assert.Single(details.GetProperty("offers").EnumerateArray());
        Assert.Equal("Market farm", offer.GetProperty("sellerName").GetString());
        Assert.Equal(7.25m, offer.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(2, offer.GetProperty("revision").GetInt32());
        Assert.True(offer.GetProperty("meetsTargetPrice").GetBoolean());

        SwitchTo(Carol, "Retailer");
        var carolQueue = (await Carol.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-requests")).GetProperty("items");
        var carolReq = Assert.Single(carolQueue.EnumerateArray());
        // Carol's Bakery owns Shop Carrots (10 sellable) + Bread (3 sellable) in the same Food category.
        Assert.Equal(13, carolReq.GetProperty("currentInventory").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Carol.PostAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/decline", new { reason = "Fully booked" })));
        var afterDecline = (await Carol.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-requests")).GetProperty("items");
        Assert.Empty(afterDecline.EnumerateArray());
        Assert.Contains("Fully booked", await ExportAsync<CatalogueData>(await MemberIdAsync(Carol), "groupRequests"));
        Assert.Contains("Revised best price", await ExportAsync<CatalogueData>(await MemberIdAsync(Alice), "groupRequests"));
    }

    [Fact]
    public async Task Should_ExpireOverdueFormingGroupsAndArchiveAfter30Days()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Slow club", productId = Carrots, targetSize = 3, scope = "Cork", deadline = Today.AddDays(3)
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));

        Clock.Advance(TimeSpan.FromDays(4));
        await Task.WhenAll(RunLifecycleAsync(), RunLifecycleAsync());

        var expired = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Expired", expired.GetProperty("group").GetProperty("status").GetString());
        Assert.False(expired.GetProperty("invitationActive").GetBoolean());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "BuyingGroupExpired");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "BuyingGroupExpired");
        await ChooseRolesAsync(Carol, "Retailer", "Customer");
        SwitchTo(Carol, "Customer");
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Carol.PostAsync($"{path}/join", null)));

        // Still active in My groups before 30 days.
        Clock.Advance(TimeSpan.FromDays(29));
        await RunLifecycleAsync();
        Assert.Contains((await Bob.GetFromJsonAsync<JsonElement>(Groups + "?mine=true")).GetProperty("items").EnumerateArray(),
            g => g.GetProperty("id").GetGuid() == groupId);

        // Archived after 30 days.
        Clock.Advance(TimeSpan.FromDays(1));
        await RunLifecycleAsync();
        var archived = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.True(archived.GetProperty("group").GetProperty("isArchived").GetBoolean());
        Assert.DoesNotContain((await Bob.GetFromJsonAsync<JsonElement>(Groups + "?mine=true")).GetProperty("items").EnumerateArray(),
            g => g.GetProperty("id").GetGuid() == groupId);
        Assert.Contains((await Bob.GetFromJsonAsync<JsonElement>(Groups + "?mine=true&archived=true")).GetProperty("items").EnumerateArray(),
            g => g.GetProperty("id").GetGuid() == groupId);
    }

    [Fact]
    public async Task Should_AllowVoluntaryDissolveWhileFormingAndBlockAfterNegotiationStarts()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid forming = await CreateAsync(Bob, new
        {
            name = "Cancelled club", productId = Carrots, targetSize = 3, scope = "Cork", deadline = Today.AddDays(10)
        });
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{Groups}/{forming}/join", null)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(Alice.PostAsync($"{Groups}/{forming}/dissolve", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Groups}/{forming}/dissolve", null)));
        Assert.Equal("Dissolved", (await Bob.GetFromJsonAsync<JsonElement>($"{Groups}/{forming}"))
            .GetProperty("group").GetProperty("status").GetString());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "BuyingGroupDissolved");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "BuyingGroupDissolved");

        // Archive dissolved group after 30 days.
        Clock.Advance(TimeSpan.FromDays(30));
        await RunLifecycleAsync();
        Assert.True((await Bob.GetFromJsonAsync<JsonElement>($"{Groups}/{forming}"))
            .GetProperty("group").GetProperty("isArchived").GetBoolean());

        // Block unilateral dissolution once negotiating.
        Guid negotiating = await CreateAsync(Bob, new
        {
            name = "Active club", productId = Carrots, targetSize = 2, scope = "Cork", deadline = Today.AddDays(10)
        });
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{Groups}/{negotiating}/join", null)));
        using var blocked = await Bob.PostAsync($"{Groups}/{negotiating}/dissolve", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var body = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("support", body.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("supportEmail").GetString()));
    }

    [Fact]
    public async Task Should_SuggestGroupsAfterThresholdWithReasonsDismissAndLifecycleRemoval()
    {
        const string home = "/api/v1/orders/customer-dashboard";
        SwitchTo(Alice, "Customer");
        SwitchTo(Bob, "Customer");
        await SetAreaAsync(Bob, "Cork");

        Guid food = await WithAsync<CatalogueDbContext, Guid>(async db => (await db.Products.FindAsync(Carrots))!.CategoryId);
        Guid[] groupIds = new Guid[6];
        for (int i = 0; i < 6; i++)
        {
            groupIds[i] = await CreateAsync(Alice, new
            {
                name = $"Group {i}", categoryId = food, targetSize = 3, scope = "Cork", deadline = Today.AddDays(5 + i)
            });
        }

        // Below threshold (2 visits): no personalised suggestions or initiation prompt.
        Guid bob = await MemberIdAsync(Bob);
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            db.CategoryVisits.Add(new CategoryVisit { MemberId = bob, Role = CommerceRole.Customer, CategoryId = food, County = "Cork", Visits = 2 });
            return await db.SaveChangesAsync();
        });
        var below = (await Bob.GetFromJsonAsync<JsonElement>(home)).GetProperty("buyingGroups");
        Assert.Empty(below.GetProperty("suggested").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, below.GetProperty("initiationPrompt").ValueKind);

        // View product detail (3rd interaction): up to 5 suggestions with plain-English match reasons.
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(Bob.GetAsync($"/api/v1/catalogue/products/{Carrots}")));
        var suggested = (await Bob.GetFromJsonAsync<JsonElement>(home)).GetProperty("buyingGroups").GetProperty("suggested").EnumerateArray().ToArray();
        Assert.Equal(5, suggested.Length);
        Assert.All(suggested, item => Assert.Contains("Food", item.GetProperty("matchReason").GetString()));

        // Dismiss first suggestion permanently (idempotent).
        Guid dismissed = suggested[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Groups}/{dismissed}/dismiss", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{Groups}/{dismissed}/dismiss", null)));
        Assert.Contains(dismissed.ToString(), await ExportAsync<CatalogueData>(bob, "dismissedGroupSuggestions"));

        // Transition three groups out of Forming (Negotiating, Expired, Dissolved) — removed automatically.
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            (await db.BuyingGroups.FindAsync(groupIds[1]))!.Status = BuyingGroupStatus.Negotiating;
            (await db.BuyingGroups.FindAsync(groupIds[2]))!.Status = BuyingGroupStatus.Expired;
            (await db.BuyingGroups.FindAsync(groupIds[3]))!.Status = BuyingGroupStatus.Dissolved;
            return await db.SaveChangesAsync();
        });
        Guid[] remaining = [.. (await Bob.GetFromJsonAsync<JsonElement>(home))
            .GetProperty("buyingGroups").GetProperty("suggested").EnumerateArray()
            .Select(g => g.GetProperty("id").GetGuid())];
        Assert.DoesNotContain(dismissed, remaining);
        Assert.DoesNotContain(groupIds[1], remaining);
        Assert.DoesNotContain(groupIds[2], remaining);
        Assert.DoesNotContain(groupIds[3], remaining);
        Assert.Equal(new[] { groupIds[4], groupIds[5] }, remaining);
    }

    [Fact]
    public async Task Should_PromptToStartGroupWhenPeersShareAlignedBrowsingInterest()
    {
        const string home = "/api/v1/orders/customer-dashboard";
        SwitchTo(Alice, "Customer");
        SwitchTo(Bob, "Customer");
        await SetAreaAsync(Bob, "Cork");
        await SetAreaAsync(Alice, "Cork");

        Guid bob = await MemberIdAsync(Bob);
        Guid alice = await MemberIdAsync(Alice);
        Guid bakeryCat = await WithAsync<CatalogueDbContext, Guid>(async db =>
        {
            Product bread = (await db.Products.FindAsync(Bread))!;
            var category = new Category { Id = Guid.NewGuid(), Name = "Artisan Bakery" };
            db.Categories.Add(category);
            bread.CategoryId = category.Id;
            db.CategoryVisits.AddRange(
                new CategoryVisit { MemberId = bob, Role = CommerceRole.Customer, CategoryId = category.Id, County = "Cork", Visits = 3 },
                new CategoryVisit { MemberId = alice, Role = CommerceRole.Customer, CategoryId = category.Id, County = "Cork", Visits = 1 });
            await db.SaveChangesAsync();
            return category.Id;
        });

        var prompt = (await Bob.GetFromJsonAsync<JsonElement>(home))
            .GetProperty("buyingGroups").GetProperty("initiationPrompt");
        Assert.Equal(bakeryCat, prompt.GetProperty("categoryId").GetGuid());
        Assert.Equal("Artisan Bakery", prompt.GetProperty("categoryName").GetString());
        Assert.Equal("Cork", prompt.GetProperty("scope").GetString());
        Assert.Equal(2, prompt.GetProperty("interestedBuyers").GetInt32());
        Assert.Contains("Artisan Bakery", prompt.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Should_CompareOffersVoteWithTieBreakerAndSelectLowestUnitPrice()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        await ChooseRolesAsync(Carol, "Retailer", "Customer");
        await WithAsync<CatalogueDbContext, int>(async db =>
        {
            Product carrots = (await db.Products.FindAsync(Carrots))!;
            db.Products.Add(new Product
            {
                Id = Guid.NewGuid(), BusinessId = Bakery, SellerRole = CommerceRole.Retailer,
                CategoryId = carrots.CategoryId, Name = "Shop Carrots", Description = "Fresh",
                Sku = "VOTE-CAR", Unit = "box", MinimumOrderQuantity = 1, Available = 30,
                UnitPrice = 9m, VatRate = 0m, State = ProductState.Active,
                CreatedAtUtc = Clock.GetUtcNow(), PublishedAtUtc = Clock.GetUtcNow(),
                Images = { new ProductImage { Id = Guid.NewGuid(), Content = [1, 2, 3] } }
            });
            return await db.SaveChangesAsync();
        });

        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Vote club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), targetPrice = 8.00m, quantity = 3
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join?quantity=2", null)));

        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();

        SwitchTo(Alice, "Wholesaler");
        using var offerA = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 7.50m, minQuantity = 2, maxQuantity = 20, deliveryTimeline = "2 days", expiryDate = Today.AddDays(14)
        });
        offerA.EnsureSuccessStatusCode();
        Guid lowOfferId = (await offerA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        SwitchTo(Carol, "Retailer");
        using var offerB = await Carol.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 8.20m, minQuantity = 2, maxQuantity = 20, deliveryTimeline = "4 days", expiryDate = Today.AddDays(14)
        });
        offerB.EnsureSuccessStatusCode();
        Guid highOfferId = (await offerB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Organiser opens multi-offer voting early; tie-breaker rule disclosed.
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{path}/voting/open", null)));
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupVotingOpened");

        var bobView = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.Contains("lowest unit price", bobView.GetProperty("voting").GetProperty("tieBreakerRule").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(22.50m, bobView.GetProperty("offers")[0].GetProperty("estimatedIndividualCost").GetDecimal());

        // Bob votes highOffer, changes to highOffer; Alice votes lowOffer -> 1-1 tie broken to lowOffer (7.50).
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId = lowOfferId })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId = highOfferId })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync($"{path}/vote", new { offerId = lowOfferId })));

        // Organiser sees live tally.
        var tally = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("offers").EnumerateArray().ToArray();
        Assert.All(tally, o => Assert.Equal(1, o.GetProperty("voteCount").GetInt32()));

        Clock.Advance(TimeSpan.FromHours(73));
        await CheckDeadlinesAsync();

        var finalised = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("Committed", finalised.GetProperty("group").GetProperty("status").GetString());
        Assert.Equal(lowOfferId, finalised.GetProperty("voting").GetProperty("winningOfferId").GetGuid());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupOfferSelected");
        Assert.Contains(lowOfferId.ToString(), await ExportAsync<CatalogueData>(await MemberIdAsync(Alice), "buyingGroups"));
    }

    [Fact]
    public async Task Should_Use48HourAcceptRejectForSingleOffer()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Single offer club", productId = Carrots, targetSize = 2, scope = "Cork", deadline = Today.AddDays(10)
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join", null)));
        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();

        SwitchTo(Alice, "Wholesaler");
        using var offer = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 7.00m, minQuantity = 1, maxQuantity = 10, deliveryTimeline = "3 days", expiryDate = Today.AddDays(14)
        });
        offer.EnsureSuccessStatusCode();
        Guid offerId = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Advance past 7-day response deadline -> 48h single-offer review opens automatically.
        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        var review = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.True(review.GetProperty("voting").GetProperty("votingOpen").GetBoolean());
        Assert.True(review.GetProperty("voting").GetProperty("isSingleOfferReview").GetBoolean());

        // Both reject -> no-offers prompt triggered after 48h.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId, accept = false })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync($"{path}/vote", new { offerId, accept = false })));

        Clock.Advance(TimeSpan.FromHours(49));
        await CheckDeadlinesAsync();
        var afterReject = await Bob.GetFromJsonAsync<JsonElement>(path);
        Assert.True(afterReject.GetProperty("bulkRequest").GetProperty("noOffersPrompted").GetBoolean());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "BulkPurchaseNoOffers");
    }

    [Fact]
    public async Task Should_ConfirmCommitmentExcludeNonRespondersAndHandleMoqShortfall()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Commit club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), quantity = 3
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join?quantity=3", null)));
        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();

        SwitchTo(Alice, "Wholesaler");
        using var offer = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 6.00m, minQuantity = 5, maxQuantity = 20, deliveryTimeline = "3 days", expiryDate = Today.AddDays(20)
        });
        offer.EnsureSuccessStatusCode();
        Guid offerId = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Trigger 48h single-offer review -> both accept -> Committed (5-day commitment window opens).
        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Clock.Advance(TimeSpan.FromHours(49));
        await CheckDeadlinesAsync();

        // Bob confirms 3 units; Alice does NOT confirm.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 3, recipientName = "Bob Byrne", phone = "021 555 0100",
            line1 = "1 Main Street", town = "Cobh", county = "Cork", postcode = "P24 AB12"
        })));
        var bobCommit = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("commitment");
        Assert.Equal("Confirmed", bobCommit.GetProperty("status").GetString());
        Assert.Equal(18.00m, bobCommit.GetProperty("totalAmount").GetDecimal());
        Assert.StartsWith("GP-", bobCommit.GetProperty("paymentInvoiceReference").GetString());

        // Advance past 5-day commitment deadline -> Alice excluded, MOQ shortfall (3 < 5) flagged.
        Clock.Advance(TimeSpan.FromDays(6));
        await CheckDeadlinesAsync();
        var afterDeadline = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("commitment");
        Assert.True(afterDeadline.GetProperty("moqShortfallDetected").GetBoolean());
        Assert.Equal(1, afterDeadline.GetProperty("excludedCount").GetInt32());
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "GroupCommitmentExcluded");
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupMoqShortfall");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "GroupMoqShortfallSeller");

        // Winning seller honours lower volume -> MOQ lowered to 3 and shortfall cleared.
        SwitchTo(Alice, "Wholesaler");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PostAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/shortfall-decision",
                new { decision = "HonourLowerVolume" })));
        SwitchTo(Bob, "Customer");
        var honoured = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("commitment");
        Assert.False(honoured.GetProperty("moqShortfallDetected").GetBoolean());
        Assert.Equal(3, honoured.GetProperty("offerMinQuantity").GetInt32());
        Assert.Contains("GP-", await ExportAsync<CatalogueData>(await MemberIdAsync(Bob), "buyingGroups"));
    }

    [Fact]
    public async Task Should_CoordinateGroupOrderFulfilmentDispatchCompletionAndDisputes()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Fulfil club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), quantity = 3
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join?quantity=3", null)));
        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();

        SwitchTo(Alice, "Wholesaler");
        using var offer = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 6.00m, minQuantity = 4, maxQuantity = 20, deliveryTimeline = "3 days", expiryDate = Today.AddDays(20)
        });
        offer.EnsureSuccessStatusCode();
        Guid offerId = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Clock.Advance(TimeSpan.FromHours(49));
        await CheckDeadlinesAsync();

        // Both confirm -> auto-finalises consolidated group order and marks group Fulfilled.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 3, recipientName = "Bob Byrne", phone = "021 555 0100",
            line1 = "1 Main St", town = "Cobh", county = "Cork", postcode = "P24 AB12"
        })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 2, recipientName = "Alice O'Neill", phone = "021 555 0200",
            line1 = "2 Quay St", town = "Cork", county = "Cork", postcode = "T12 XY34"
        })));
        Assert.Equal("Fulfilled", (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("group").GetProperty("status").GetString());
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "GroupOrderCreated");

        SwitchTo(Alice, "Wholesaler");
        var orderJson = Assert.Single((await Alice.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-orders"))
            .GetProperty("items").EnumerateArray());
        Guid orderId = orderJson.GetProperty("id").GetGuid();
        Assert.Equal(5, orderJson.GetProperty("totalQuantity").GetInt32());
        Assert.Equal(2, orderJson.GetProperty("manifests").GetArrayLength());

        // Cannot skip Processing -> Dispatched.
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new
            {
                status = "Dispatched", estimatedDeliveryDate = Today.AddDays(3), trackingReference = "TRK-123"
            })));

        // Sequential transitions: Processing -> Dispatched -> Delivered.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new { status = "Processing" })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new
            {
                status = "Dispatched", estimatedDeliveryDate = Today.AddDays(3), trackingReference = "TRK-123"
            })));
        Assert.Contains(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupOrderDispatched" && Read(a).Item3?.Contains("TRK-123") == true);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new { status = "Delivered" })));

        // Bob confirms receipt; Alice raises a portion dispute within 14 days (blocks auto-complete & alerts seller).
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsync($"{path}/order/confirm-receipt", null)));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsJsonAsync($"{path}/order/dispute", new
        {
            reason = "Damaged", notes = "One box crushed"
        })));
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "GroupOrderDisputeRaised");

        Clock.Advance(TimeSpan.FromDays(15));
        await RunAutoCompleteAsync();
        Assert.Equal("Delivered", (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("groupOrder").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/order/dispute", new
        {
            reason = "Missing", notes = "Too late"
        })));
    }

    [Fact]
    public async Task Should_AutoCompleteGroupOrderAfter14DaysWithRatingPrompts()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Auto complete club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), quantity = 2
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join?quantity=2", null)));
        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();

        SwitchTo(Alice, "Wholesaler");
        using var offer = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 6.00m, minQuantity = 2, maxQuantity = 20, deliveryTimeline = "2 days", expiryDate = Today.AddDays(20)
        });
        offer.EnsureSuccessStatusCode();
        Guid offerId = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Clock.Advance(TimeSpan.FromHours(49));
        await CheckDeadlinesAsync();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 2, recipientName = "Bob", phone = "021 555 0100", line1 = "1 Main", town = "Cobh", county = "Cork"
        })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 2, recipientName = "Alice", phone = "021 555 0200", line1 = "2 Main", town = "Cork", county = "Cork"
        })));

        SwitchTo(Alice, "Wholesaler");
        Guid orderId = (await Alice.GetFromJsonAsync<JsonElement>("/api/v1/catalogue/me/group-orders"))
            .GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new { status = "Processing" })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new
            {
                status = "Dispatched", estimatedDeliveryDate = Today.AddDays(2), trackingReference = "TRK-999"
            })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-orders/{orderId}/status", new { status = "Delivered" })));

        Clock.Advance(TimeSpan.FromDays(15));
        await RunAutoCompleteAsync();
        SwitchTo(Bob, "Customer");
        Assert.Equal("Complete", (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("groupOrder").GetProperty("status").GetString());
        Assert.Single(await AlertsAsync(Bob), a => Read(a).Item1 == "GroupOrderCompleted");
        Assert.Single(await AlertsAsync(Alice), a => Read(a).Item1 == "GroupOrderCompletedSeller");
    }

    [Fact]
    public async Task Should_GenerateIndividualGroupPurchaseInvoicesWithIsolationIndependentOverdueAndSellerView()
    {
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Guid groupId = await CreateAsync(Bob, new
        {
            name = "Invoice club", productId = Carrots, targetSize = 2, scope = "Cork",
            deadline = Today.AddDays(10), quantity = 3
        });
        string path = $"{Groups}/{groupId}";
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsync($"{path}/join?quantity=2", null)));
        Guid requestId = (await Bob.GetFromJsonAsync<JsonElement>(path))
            .GetProperty("bulkRequest").GetProperty("id").GetGuid();

        SwitchTo(Alice, "Wholesaler");
        using var offer = await Alice.PutAsJsonAsync($"/api/v1/catalogue/me/group-requests/{requestId}/offer", new
        {
            unitPrice = 6.50m, minQuantity = 2, maxQuantity = 20, deliveryTimeline = "3 days", expiryDate = Today.AddDays(20)
        });
        Assert.Equal(HttpStatusCode.OK, offer.StatusCode);
        Guid offerId = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Clock.Advance(TimeSpan.FromDays(8));
        await CheckDeadlinesAsync();
        SwitchTo(Bob, "Customer");
        SwitchTo(Alice, "Customer");
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PutAsJsonAsync($"{path}/vote", new { offerId, accept = true })));
        Clock.Advance(TimeSpan.FromHours(49));
        await CheckDeadlinesAsync();

        // Both members confirm -> individual orders + invoices generated atomically.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Bob.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 3, recipientName = "Bob Byrne", phone = "021 555 0100",
            line1 = "1 Main St", town = "Cobh", county = "Cork", postcode = "P24 AB12"
        })));
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(Alice.PostAsJsonAsync($"{path}/commit", new
        {
            quantity = 2, recipientName = "Alice O'Neill", phone = "021 555 0200",
            line1 = "2 Quay St", town = "Cork", county = "Cork", postcode = "T12 XY34"
        })));

        // Bob sees only his own invoice, badged Group Purchase, with OrderId linked on the group order summary.
        JsonElement bobGroupOrder = (await Bob.GetFromJsonAsync<JsonElement>(path)).GetProperty("groupOrder");
        Guid bobOrderId = bobGroupOrder.GetProperty("orderId").GetGuid();
        int bobInvoiceNumber = bobGroupOrder.GetProperty("invoiceNumber").GetInt32();
        Assert.True(bobInvoiceNumber >= 1);

        JsonElement bobOrders = await Bob.GetFromJsonAsync<JsonElement>("/api/v1/orders");
        var bobOrderRow = Assert.Single(bobOrders.GetProperty("orders").EnumerateArray());
        Assert.Equal(bobOrderId, bobOrderRow.GetProperty("id").GetGuid());
        Assert.True(bobOrderRow.GetProperty("isGroupPurchase").GetBoolean());
        Assert.Equal("Invoice club", bobOrderRow.GetProperty("groupName").GetString());
        Assert.Equal(19.50m, bobOrderRow.GetProperty("total").GetDecimal());

        // Download Bob's PDF invoice.
        using HttpResponseMessage bobPdf = await Bob.GetAsync($"/api/v1/orders/{bobOrderId}/invoice");
        Assert.Equal(HttpStatusCode.OK, bobPdf.StatusCode);
        Assert.Equal("application/pdf", bobPdf.Content.Headers.ContentType?.MediaType);

        // Alice has her own distinct invoice.
        JsonElement aliceGroupOrder = (await Alice.GetFromJsonAsync<JsonElement>(path)).GetProperty("groupOrder");
        Guid aliceOrderId = aliceGroupOrder.GetProperty("orderId").GetGuid();
        Assert.NotEqual(bobOrderId, aliceOrderId);
        Assert.Equal(13.00m, (await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{aliceOrderId}")).GetProperty("total").GetDecimal());

        // Bob cannot view Alice's order or invoice.
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Bob.GetAsync($"/api/v1/orders/{aliceOrderId}")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(Bob.GetAsync($"/api/v1/orders/{aliceOrderId}/invoice")));

        // Verify DocumentEmail queued for both orders.
        int emailCount = await WithAsync<CoopMarket.Api.Modules.Ordering.Data.OrderingDbContext, int>(db =>
            db.DocumentEmails.CountAsync(e => (e.OrderId == bobOrderId || e.OrderId == aliceOrderId) &&
                                              e.Kind == CoopMarket.Api.Modules.Ordering.Data.DocumentKind.Invoice));
        Assert.Equal(2, emailCount);

        // Winning seller sees consolidated group order entry with 2 member invoices.
        SwitchTo(Alice, "Wholesaler");
        JsonElement received = await Alice.GetFromJsonAsync<JsonElement>("/api/v1/orders?received=true");
        var consolidated = Assert.Single(received.GetProperty("groupOrders").EnumerateArray());
        Assert.Equal("Invoice club", consolidated.GetProperty("groupName").GetString());
        Assert.Equal(5, consolidated.GetProperty("totalQuantity").GetInt32());
        Assert.Equal(32.50m, consolidated.GetProperty("totalValue").GetDecimal());
        Assert.Equal(2, consolidated.GetProperty("invoiceCount").GetInt32());
        Assert.Equal(2, consolidated.GetProperty("memberInvoices").GetArrayLength());

        // Seller records payment ONLY for Bob's invoice.
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(
            Alice.PutAsJsonAsync($"/api/v1/orders/{bobOrderId}/payments/{Guid.NewGuid()}", new
            {
                amount = 19.50m, paidOn = Today, method = "BankTransfer", reference = "BOB-PAID"
            })));

        // Advance past due date and run LatePayments -> Alice's invoice becomes Overdue independently while Bob stays Paid.
        Clock.Advance(TimeSpan.FromDays(40));
        await WithAsync<CoopMarket.Api.Modules.Ordering.LatePayments, int>(async late =>
        {
            await late.CheckAsync(CancellationToken.None);
            return 0;
        });
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<CoopMarket.Api.Modules.Ordering.Data.OrderingDbContext>, int>(async alerts =>
        {
            await alerts.DeliverAsync(CancellationToken.None);
            return 0;
        });

        Assert.Equal("Paid", (await Bob.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{bobOrderId}"))
            .GetProperty("invoice").GetProperty("status").GetString());
        Assert.Equal("Overdue", (await Alice.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{aliceOrderId}"))
            .GetProperty("invoice").GetProperty("status").GetString());
        Assert.DoesNotContain(await AlertsAsync(Bob), a => Read(a).Item1 == "PaymentOverdue");
    }

    private async Task RunAutoCompleteAsync()
    {
        await WithAsync<GroupOrderFulfilment, int>(async fulfilment =>
        {
            await fulfilment.CheckAutoCompleteAsync(CancellationToken.None);
            return 0;
        });
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<CatalogueDbContext>, int>(async alerts =>
        {
            await alerts.DeliverAsync(CancellationToken.None);
            return 0;
        });
    }

    private async Task RunLifecycleAsync()
    {
        await WithAsync<BuyingGroupLifecycle, int>(async lifecycle =>
        {
            await lifecycle.CheckAsync(CancellationToken.None);
            return 0;
        });
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<CatalogueDbContext>, int>(async alerts =>
        {
            await alerts.DeliverAsync(CancellationToken.None);
            return 0;
        });
    }

    private async Task CheckDeadlinesAsync()
    {
        await WithAsync<BulkPurchaseRequests, int>(async service =>
        {
            await service.CheckDeadlinesAsync(CancellationToken.None);
            return 0;
        });
        await WithAsync<CoopMarket.Api.Modules.Alerts.AlertSender<CatalogueDbContext>, int>(async alerts =>
        {
            await alerts.DeliverAsync(CancellationToken.None);
            return 0;
        });
    }

    private async Task<Guid> OpenBusinessWithIncompleteProfileAsync(HttpClient client)
    {
        Guid memberId = await MemberIdAsync(client);
        return await WithAsync<CoopMarket.Api.Modules.Commerce.ICommerceDirectory, Guid>(
            async commerce => (await commerce.EnsureBusinessAsync(memberId, CancellationToken.None)).Id);
    }
}
