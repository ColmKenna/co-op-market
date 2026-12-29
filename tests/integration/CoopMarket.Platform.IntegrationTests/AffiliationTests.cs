using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Modules;
using CoopMarket.Modules.Refusals;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers Step 4.3 salesperson–wholesaler discovery, affiliation requests, decisions, endings and hiding.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class AffiliationTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromSeconds(1)
    };

    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public AffiliationTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting("Suspension:ContactEmail", "help@coop-market.example");
            builder.UseSetting($"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}", _connectionString);
            builder.UseTestAuthentication();
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(_clock));
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new CommerceDbContext(
            new DbContextOptionsBuilder<CommerceDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_ListOnlyCompleteVisibleWholesalers_EscapeLikeWildcards_AndValidatePaging()
    {
        using HttpClient completeOne = await SignInAsync("w1", "Wholesaler One");
        Guid w1Business = await CreateBusinessAsync(completeOne, "Wholesaler", "100% Organic Foods", isComplete: true);

        using HttpClient completeTwo = await SignInAsync("w2", "Wholesaler Two");
        await CreateBusinessAsync(completeTwo, "Wholesaler", "Shannon Valley Co", isComplete: true);

        using HttpClient incomplete = await SignInAsync("w3", "Incomplete");
        Guid incompleteBusiness = await CreateBusinessAsync(incomplete, "Wholesaler", "Unfinished Farm", isComplete: false);

        using HttpClient retailerOnly = await SignInAsync("r1", "Retailer");
        await CreateBusinessAsync(retailerOnly, "Retailer", "Corner Shop", isComplete: true);

        using HttpClient dualRole = await SignInAsync("sp1", "Sam Sales");
        await dualRole.PutAsJsonAsync(
            "/api/v1/commerce/me/roles",
            new { roles = new[] { "Salesperson", "Wholesaler" }, defaultRole = "Wholesaler" });
        await SaveCompleteBusinessAsync(dualRole, "Sam Own Wholesale");

        using HttpClient sp = await SignInWithHeaderAsync(dualRole, "Salesperson");

        // All eligible wholesalers listed (excludes incomplete, retailer-only and salesperson's own business).
        JsonElement all = await sp.GetFromJsonAsync<JsonElement>("/api/v1/commerce/wholesalers");
        string[] names = [.. all.GetProperty("wholesalers").EnumerateArray().Select(w => w.GetProperty("name").GetString()!)];
        Assert.Equal(["100% Organic Foods", "Shannon Valley Co"], names);
        Assert.False(all.GetProperty("hasMore").GetBoolean());

        // Literal % must not act as a wildcard.
        JsonElement literalPercent = await sp.GetFromJsonAsync<JsonElement>(
            $"/api/v1/commerce/wholesalers?query={Uri.EscapeDataString("100%")}");
        Assert.Equal(
            ["100% Organic Foods"],
            literalPercent.GetProperty("wholesalers").EnumerateArray().Select(w => w.GetProperty("name").GetString()!));

        // Requesting an incomplete wholesaler returns 404.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await sp.PutAsJsonAsync($"/api/v1/commerce/affiliations/{Guid.NewGuid()}", new { businessId = incompleteBusiness })).StatusCode);

        // Invalid page and oversized query are rejected.
        Assert.Equal(HttpStatusCode.BadRequest, (await sp.GetAsync("/api/v1/commerce/wholesalers?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sp.GetAsync("/api/v1/commerce/wholesalers?page=1001")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await sp.GetAsync($"/api/v1/commerce/wholesalers?query={new string('a', 121)}")).StatusCode);

        // Verify exact business ID is returned for the match.
        Assert.Equal(
            w1Business,
            literalPercent.GetProperty("wholesalers")[0].GetProperty("businessId").GetGuid());
    }

    [Fact]
    public async Task Pending_and_active_affiliations_page_independently()
    {
        using HttpClient wholesaler = await SignInAsync("w1", "Wally");
        Guid businessId = await CreateBusinessAsync(wholesaler, "Wholesaler", "Shop", isComplete: true);
        Guid owner = await MemberIdAsync(wholesaler);
        await using var db = new CommerceDbContext(
            new DbContextOptionsBuilder<CommerceDbContext>().UseSqlServer(_connectionString).Options);
        var now = _clock.GetUtcNow();
        foreach (var status in new[] { AffiliationStatus.Pending, AffiliationStatus.Accepted })
        {
            for (int i = 0; i < 21; i++)
                db.Affiliations.Add(new Affiliation
                {
                    Id = Guid.NewGuid(), BusinessId = businessId, WholesalerMemberId = owner,
                    SalespersonMemberId = Guid.NewGuid(), RequestedAtUtc = now.AddMinutes(-i), Status = status,
                    DecidedAtUtc = status == AffiliationStatus.Accepted ? now : null
                });
        }
        await db.SaveChangesAsync();

        const string url = "/api/v1/commerce/me/affiliations";
        JsonElement first = await wholesaler.GetFromJsonAsync<JsonElement>(url);
        JsonElement second = await wholesaler.GetFromJsonAsync<JsonElement>(url + "?activePage=2");
        Assert.True(first.GetProperty("moreActive").GetBoolean());
        Assert.False(second.GetProperty("moreActive").GetBoolean());
        Assert.True(second.GetProperty("morePending").GetBoolean());
        Assert.Equal(20, first.GetProperty("active").GetArrayLength());
        Assert.Equal(first.GetProperty("pending").GetRawText(), second.GetProperty("pending").GetRawText());
        Guid last = Assert.Single(second.GetProperty("active").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.DoesNotContain(first.GetProperty("active").EnumerateArray(), item => item.GetProperty("id").GetGuid() == last);
        Assert.Equal(HttpStatusCode.BadRequest, (await wholesaler.GetAsync(url + "?pendingPage=0")).StatusCode);
    }

    [Fact]
    public async Task Should_HandleRequestIdempotencyConflictsAlertsAndTruncation()
    {
        string longName = new('E', 120);
        using HttpClient wholesaler = await SignInAsync("w1", "Wally");
        Guid businessId = await CreateBusinessAsync(wholesaler, "Wholesaler", longName, isComplete: true);

        using HttpClient salesperson = await SignInAsync("s1", "Sally");
        await salesperson.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Salesperson" } });

        // Note longer than 500 characters rejected.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await salesperson.PutAsJsonAsync(
                $"/api/v1/commerce/affiliations/{Guid.NewGuid()}",
                new { businessId, note = new string('n', 501) })).StatusCode);

        // Request succeeds, blank note normalizes to null, repeating same ID is idempotent.
        Guid firstId = Guid.NewGuid();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await salesperson.PutAsJsonAsync(
                $"/api/v1/commerce/affiliations/{firstId}",
                new { businessId, note = "   " })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await salesperson.PutAsJsonAsync(
                $"/api/v1/commerce/affiliations/{firstId}",
                new { businessId, note = "ignored" })).StatusCode);

        // Second waiting request for the same wholesaler returns 409 Conflict.
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await salesperson.PutAsJsonAsync(
                $"/api/v1/commerce/affiliations/{Guid.NewGuid()}",
                new { businessId, note = "Second try" })).StatusCode);

        // Wholesaler sees pending request with null note and receives truncated AffiliationRequested alert.
        JsonElement queue = await wholesaler.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me/affiliations");
        JsonElement pending = Assert.Single(queue.GetProperty("pending").EnumerateArray());
        Assert.Equal(firstId, pending.GetProperty("id").GetGuid());
        Assert.Equal("Sally", pending.GetProperty("salespersonName").GetString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("note").ValueKind);

        JsonElement alert = Assert.Single(await AlertsAsync(wholesaler));
        Assert.Equal("AffiliationRequested", alert.GetProperty("kind").GetString());
        Assert.Equal(firstId, alert.GetProperty("subjectId").GetGuid());
        Assert.Equal(100, alert.GetProperty("title").GetString()!.Length);
        Assert.Equal("Sally", alert.GetProperty("actorName").GetString());
    }

    [Fact]
    public async Task Should_AllowAcceptDeclineReRequestMultipleWholesalersAndEndByEitherSide()
    {
        using HttpClient w1 = await SignInAsync("w1", "Wally One");
        Guid b1 = await CreateBusinessAsync(w1, "Wholesaler", "Emerald Growers", isComplete: true);
        using HttpClient w2 = await SignInAsync("w2", "Wally Two");
        Guid b2 = await CreateBusinessAsync(w2, "Wholesaler", "Atlantic Catch", isComplete: true);
        using HttpClient sp = await SignInAsync("s1", "Sally Rep");
        await sp.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Salesperson" } });

        // Send requests to both wholesalers.
        Guid a1 = Guid.NewGuid(), a2 = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{a1}", new { businessId = b1, note = "Covering Cork" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{a2}", new { businessId = b2, note = "Covering Kerry" })).StatusCode);

        // Missing accept flag returns validation problem.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await w1.PostAsJsonAsync($"/api/v1/commerce/affiliations/{a1}/decision", new { })).StatusCode);

        // w1 accepts a1; w2 declines a2.
        Assert.Equal(HttpStatusCode.NoContent, (await w1.PostAsJsonAsync(
            $"/api/v1/commerce/affiliations/{a1}/decision", new { accept = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w2.PostAsJsonAsync(
            $"/api/v1/commerce/affiliations/{a2}/decision", new { accept = false })).StatusCode);

        // Requesting again while active returns 409; after decline, a new request is allowed.
        Assert.Equal(HttpStatusCode.Conflict, (await sp.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{Guid.NewGuid()}", new { businessId = b1 })).StatusCode);
        Guid a2Retry = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{a2Retry}", new { businessId = b2, note = "Retry" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w2.PostAsJsonAsync(
            $"/api/v1/commerce/affiliations/{a2Retry}/decision", new { accept = true })).StatusCode);

        // Salesperson now represents both wholesalers.
        JsonElement mine = await sp.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me/wholesalers");
        Assert.Equal(2, mine.GetProperty("active").GetArrayLength());
        Assert.Empty(mine.GetProperty("pending").EnumerateArray());

        // Wholesaler ends a1 -> salesperson gets AffiliationEndedByWholesaler.
        Assert.Equal(HttpStatusCode.NoContent, (await w1.PostAsync($"/api/v1/commerce/affiliations/{a1}/ending", null)).StatusCode);
        // Salesperson ends a2Retry -> wholesaler gets AffiliationEndedBySalesperson.
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PostAsync($"/api/v1/commerce/affiliations/{a2Retry}/ending", null)).StatusCode);

        string[] spAlertKinds = [.. (await AlertsAsync(sp)).Select(a => a.GetProperty("kind").GetString()!)];
        Assert.Contains("AffiliationAccepted", spAlertKinds);
        Assert.Contains("AffiliationDeclined", spAlertKinds);
        Assert.Contains("AffiliationEndedByWholesaler", spAlertKinds);

        string[] w2AlertKinds = [.. (await AlertsAsync(w2)).Select(a => a.GetProperty("kind").GetString()!)];
        Assert.Contains("AffiliationEndedBySalesperson", w2AlertKinds);

        // Salesperson can also withdraw a waiting request.
        Guid withdrawn = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{withdrawn}", new { businessId = b1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PostAsync($"/api/v1/commerce/affiliations/{withdrawn}/ending", null)).StatusCode);
        Assert.Empty((await w1.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me/affiliations")).GetProperty("pending").EnumerateArray());
    }

    [Fact]
    public async Task Should_ForbidOtherMembersAndLogRefusals()
    {
        using HttpClient w1 = await SignInAsync("w1", "Wally");
        Guid b1 = await CreateBusinessAsync(w1, "Wholesaler", "Wally Trade", isComplete: true);
        using HttpClient otherWholesaler = await SignInAsync("w2", "Other");
        await CreateBusinessAsync(otherWholesaler, "Wholesaler", "Other Trade", isComplete: true);
        using HttpClient sp = await SignInAsync("s1", "Sally");
        await sp.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Salesperson" } });

        Guid affiliationId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await sp.PutAsJsonAsync(
            $"/api/v1/commerce/affiliations/{affiliationId}", new { businessId = b1 })).StatusCode);

        // Another wholesaler cannot decide or end it; wholesaler cannot end a pending request.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await otherWholesaler.PostAsJsonAsync($"/api/v1/commerce/affiliations/{affiliationId}/decision", new { accept = true })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await otherWholesaler.PostAsync($"/api/v1/commerce/affiliations/{affiliationId}/ending", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await w1.PostAsync($"/api/v1/commerce/affiliations/{affiliationId}/ending", null)).StatusCode);

        // Wholesaler cannot access salesperson search endpoint.
        Assert.Equal(HttpStatusCode.Forbidden, (await w1.GetAsync("/api/v1/commerce/wholesalers")).StatusCode);

        RefusedRequest[] refused = [.. await RefusalRecords.ReadAsync(_connectionString)];
        Assert.Equal(3, refused.Length);
    }

    [Fact]
    public async Task Should_HideSuspendedWholesalerFromSearchAndRestoreOnReinstate()
    {
        using HttpClient admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "root|api|SysAdmin|root");

        using HttpClient w1 = await SignInAsync("w1", "Wally");
        Guid w1Id = await MemberIdAsync(w1);
        Guid b1 = await CreateBusinessAsync(w1, "Wholesaler", "Visible Foods", isComplete: true);
        using HttpClient sp = await SignInAsync("s1", "Sally");
        await sp.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Salesperson" } });

        Assert.Single((await sp.GetFromJsonAsync<JsonElement>("/api/v1/commerce/wholesalers")).GetProperty("wholesalers").EnumerateArray());

        Guid suspensionId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(
            $"/api/v1/suspensions/{suspensionId}", new { memberId = w1Id, reason = "Investigation" })).StatusCode);

        // Hidden immediately via IMemberDirectory check and via Businesses.IsHidden once applied.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await sp.PutAsJsonAsync($"/api/v1/commerce/affiliations/{Guid.NewGuid()}", new { businessId = b1 })).StatusCode);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await WaitForAsync(async () =>
            (await sp.GetFromJsonAsync<JsonElement>("/api/v1/commerce/wholesalers")).GetProperty("wholesalers").GetArrayLength() == 0);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/suspensions/{suspensionId}/ending", null)).StatusCode);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await WaitForAsync(async () =>
            (await sp.GetFromJsonAsync<JsonElement>("/api/v1/commerce/wholesalers")).GetProperty("wholesalers").GetArrayLength() == 1);
    }

    private async Task<HttpClient> SignInAsync(string account, string displayName)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, $"{account}|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private Task<HttpClient> SignInWithHeaderAsync(HttpClient source, string role)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = source.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Add("X-Active-Role", role);
        return Task.FromResult(client);
    }

    private static async Task<Guid> MemberIdAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName = "Ignored" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateBusinessAsync(HttpClient client, string role, string name, bool isComplete)
    {
        using HttpResponseMessage roleResponse = await client.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { role } });
        roleResponse.EnsureSuccessStatusCode();
        return isComplete
            ? await SaveCompleteBusinessAsync(client, name)
            : await SaveDraftBusinessAsync(client, name);
    }

    private static async Task<Guid> SaveCompleteBusinessAsync(HttpClient client, string name)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name,
            contactEmail = "trade@example.ie",
            isNotVatRegistered = true,
            addressLine1 = "1 Quay Road",
            place = "Cork"
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SaveDraftBusinessAsync(HttpClient client, string name)
    {
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name,
            isNotVatRegistered = false
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement[]> AlertsAsync(HttpClient client)
    {
        JsonElement response = await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts");
        return [.. response.GetProperty("alerts").EnumerateArray()];
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
                return;
            await Task.Delay(100);
        }

        Assert.True(await condition());
    }
}
