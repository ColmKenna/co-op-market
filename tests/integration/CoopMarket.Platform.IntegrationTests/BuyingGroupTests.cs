using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Places;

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
}
