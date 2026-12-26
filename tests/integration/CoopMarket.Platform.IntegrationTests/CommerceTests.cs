using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Modules;
using CoopMarket.Modules.Refusals;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Covers US-056 marketplace role selection and the shared Wholesaler/Retailer business profile.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class CommerceTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero))
    {
        AutoAdvanceAmount = TimeSpan.FromMinutes(1)
    };

    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public CommerceTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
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
    public async Task Should_StartWithNoRoles_BecauseMarketplaceRolesAreOptional()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");

        JsonElement profile = await alice.GetFromJsonAsync<JsonElement>("/api/v1/commerce/me");

        Assert.NotEqual(Guid.Empty, profile.GetProperty("memberId").GetGuid());
        Assert.Empty(profile.GetProperty("roles").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("defaultRole").ValueKind);
        Assert.False(profile.GetProperty("needsBusinessProfile").GetBoolean());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("business").ValueKind);
    }

    [Fact]
    public async Task Should_RequireDefaultRoleForMultipleRoles_And_AddWithoutRemoving()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");

        // Single role sets itself as default.
        using HttpResponseMessage single = await alice.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles = new[] { "Customer" } });
        Assert.Equal(HttpStatusCode.OK, single.StatusCode);
        JsonElement singleBody = await single.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["Customer"], ReadRoles(singleBody));
        Assert.Equal("Customer", singleBody.GetProperty("defaultRole").GetString());
        Assert.False(singleBody.GetProperty("needsBusinessProfile").GetBoolean());

        // Single role with mismatched default is rejected.
        Assert.Equal(["defaultRole"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer" }, defaultRole = "Retailer" })));

        // Multiple roles require a default role that is one of them.
        Assert.Equal(["defaultRole"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer", "Retailer" } })));
        Assert.Equal(["defaultRole"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer", "Retailer" }, defaultRole = "Wholesaler" })));

        // Adding Retailer and choosing it as default switches cleanly inside the filtered unique index.
        using HttpResponseMessage multi = await alice.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles = new[] { "Customer", "Retailer" }, defaultRole = "Retailer" });
        Assert.Equal(HttpStatusCode.OK, multi.StatusCode);
        JsonElement multiBody = await multi.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["Retailer", "Customer"], ReadRoles(multiBody));
        Assert.Equal("Retailer", multiBody.GetProperty("defaultRole").GetString());
        Assert.True(multiBody.GetProperty("needsBusinessProfile").GetBoolean());

        // Switching default back to Customer works cleanly.
        using HttpResponseMessage switched = await alice.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles = new[] { "Customer", "Retailer" }, defaultRole = "Customer" });
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        Assert.Equal("Customer", (await switched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("defaultRole").GetString());

        // Roles cannot be removed.
        Assert.Equal(["roles"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Retailer" }, defaultRole = "Retailer" })));

        // Unknown, numeric, or empty roles are rejected.
        Assert.Equal(["roles"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = Array.Empty<string>() })));
        Assert.Equal(["roles"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "1" } })));
        Assert.Equal(["roles"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer", "Unknown" }, defaultRole = "Customer" })));
    }

    [Fact]
    public async Task Should_LeaveOneDefaultRole_When_RoleSavesArriveTogether()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");

        HttpResponseMessage[] responses = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(index => alice.PutAsJsonAsync(
                "/api/v1/commerce/me/roles",
                new { roles = new[] { "Wholesaler", "Retailer" }, defaultRole = index % 2 == 0 ? "Wholesaler" : "Retailer" })));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        foreach (HttpResponseMessage response in responses)
            response.Dispose();

        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        CommerceDbContext db = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        List<MemberRole> saved = await db.MemberRoles.AsNoTracking().ToListAsync();
        Assert.Equal(2, saved.Count);
        Assert.Single(saved, role => role.IsDefault);
    }

    [Theory]
    [InlineData("Salesperson")]
    [InlineData("Customer")]
    public async Task Should_ForbidAndLogBusinessProfileAccess_ForRolesWithoutBusinessProfile(string role)
    {
        using HttpClient bob = await SignInAsync("bob", "Bobby");
        using HttpResponseMessage assign = await bob.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { role } });
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        using HttpResponseMessage save = await bob.PutAsJsonAsync(
            "/api/v1/commerce/me/business", new { name = "Nope", contactEmail = "", isNotVatRegistered = true });
        using HttpResponseMessage history = await bob.GetAsync("/api/v1/commerce/me/business/changes");

        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, history.StatusCode);
        RefusedRequest[] refused = [.. await RefusalRecords.ReadAsync(_connectionString)];
        Assert.Equal(2, refused.Length);
        Assert.All(refused, item => Assert.Equal("bob", item.AccountId));
    }

    [Fact]
    public async Task Should_AllowDraftSaves_ShareOneProfileAcrossWholesalerAndRetailer_AndRecordHistory()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");
        using HttpResponseMessage assign = await alice.PutAsJsonAsync(
            "/api/v1/commerce/me/roles", new { roles = new[] { "Wholesaler", "Retailer" }, defaultRole = "Wholesaler" });
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        // Save unfinished draft with just name and town.
        using HttpResponseMessage draftResponse = await alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "  Emerald Growers  ",
            contactEmail = "",
            isNotVatRegistered = false,
            vatNumber = "",
            addressLine1 = "",
            addressLine2 = "",
            place = "cobh, co. cork",
            postcode = ""
        });
        Assert.Equal(HttpStatusCode.OK, draftResponse.StatusCode);
        JsonElement draft = await draftResponse.Content.ReadFromJsonAsync<JsonElement>();
        Guid businessId = draft.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, businessId);
        Assert.Equal("Emerald Growers", draft.GetProperty("name").GetString());
        Assert.Equal("Cobh, Co. Cork", draft.GetProperty("place").GetString());
        Assert.False(draft.GetProperty("isComplete").GetBoolean());
        Assert.Equal(["contactEmail", "vat", "addressLine1"], draft.GetProperty("missingFields").EnumerateArray().Select(x => x.GetString()));

        // Repeating identical values does not add a duplicate history row.
        using HttpResponseMessage unchanged = await alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Emerald Growers",
            contactEmail = "",
            isNotVatRegistered = false,
            vatNumber = "",
            addressLine1 = "",
            addressLine2 = "",
            place = "Cobh, Co. Cork",
            postcode = ""
        });
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);

        // Complete the profile with an Irish VAT number (lowercase with spaces gets normalized).
        using HttpResponseMessage completedResponse = await alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Emerald Growers",
            contactEmail = "trade@emerald.ie",
            isNotVatRegistered = false,
            vatNumber = "ie 1234567 t",
            addressLine1 = "12 Harbour View",
            addressLine2 = "Unit 2",
            place = "Cobh, Co. Cork",
            postcode = "p24 ab12"
        });
        Assert.Equal(HttpStatusCode.OK, completedResponse.StatusCode);
        JsonElement completed = await completedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(businessId, completed.GetProperty("id").GetGuid());
        Assert.True(completed.GetProperty("isComplete").GetBoolean());
        Assert.Empty(completed.GetProperty("missingFields").EnumerateArray());
        Assert.Equal("IE1234567T", completed.GetProperty("vatNumber").GetString());
        Assert.Equal("P24 AB12", completed.GetProperty("postcode").GetString());

        JsonElement[] changes = await alice.GetFromJsonAsync<JsonElement[]>("/api/v1/commerce/me/business/changes") ?? [];
        Assert.Equal(2, changes.Length);
        Assert.Equal("Contact email, VAT number, Address line 1, Address line 2, Postcode", changes[0].GetProperty("changedFields").GetString());
        Assert.True(changes[0].GetProperty("isComplete").GetBoolean());
        Assert.Equal("Created", changes[1].GetProperty("changedFields").GetString());
        Assert.False(changes[1].GetProperty("isComplete").GetBoolean());
        Assert.True(changes[0].GetProperty("changedAtUtc").GetDateTimeOffset() > changes[1].GetProperty("changedAtUtc").GetDateTimeOffset());
    }

    [Theory]
    [InlineData("IE1234567T", false, "IE1234567T")]
    [InlineData("XI123456789", false, "XI123456789")]
    [InlineData("GB123456789", false, "GB123456789")]
    [InlineData(null, true, null)]
    public async Task Should_AcceptIrishNiUkVatNumbers_AndNotVatRegisteredOption(
        string? vatNumber, bool isNotVatRegistered, string? expectedVat)
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");
        await alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Wholesaler" } });

        using HttpResponseMessage response = await alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Belfast Goods",
            contactEmail = "hello@belfastgoods.co.uk",
            isNotVatRegistered,
            vatNumber,
            addressLine1 = "5 High Street",
            place = "Belfast, Northern Ireland",
            postcode = "BT1 1AA"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement saved = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(saved.GetProperty("isComplete").GetBoolean());
        Assert.Equal(expectedVat, saved.GetProperty("vatNumber").GetString());
    }

    [Fact]
    public async Task Should_RejectInvalidBusinessFields()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");
        await alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Retailer" } });

        Assert.Equal(["contactEmail", "place", "vatNumber"], await ErrorsAsync(alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Bad Co",
            contactEmail = "not-an-email",
            isNotVatRegistered = false,
            vatNumber = "XX12345",
            addressLine1 = "1 Main St",
            place = "123 Not A Town"
        })));

        Assert.Equal(["vatNumber"], await ErrorsAsync(alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
        {
            name = "Bad Co",
            contactEmail = "ok@example.ie",
            isNotVatRegistered = true,
            vatNumber = "IE1234567T",
            addressLine1 = "1 Main St",
            place = "Cork"
        })));

        Assert.Equal(["addressLine1", "addressLine2", "contactEmail", "name", "postcode"], await ErrorsAsync(
            alice.PutAsJsonAsync("/api/v1/commerce/me/business", new
            {
                name = new string('n', Business.NameMaxLength + 1),
                contactEmail = new string('e', Business.ContactEmailMaxLength + 1),
                isNotVatRegistered = true,
                addressLine1 = new string('a', Business.AddressLineMaxLength + 1),
                addressLine2 = new string('b', Business.AddressLineMaxLength + 1),
                place = "Cork",
                postcode = new string('p', Business.PostcodeMaxLength + 1)
            })));
    }

    [Fact]
    public async Task Should_RequireAuthenticationAndAMemberProfile()
    {
        using HttpClient visitor = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/v1/commerce/me")).StatusCode);

        using HttpClient noProfile = _factory.CreateClient();
        noProfile.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "stranger|api");
        Assert.Equal(HttpStatusCode.Forbidden, (await noProfile.GetAsync("/api/v1/commerce/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noProfile.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer" } })).StatusCode);
    }

    [Fact]
    public async Task Should_EnforceActiveRoleHeaderAndLogRefusalsWithoutReLogin()
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");
        using HttpResponseMessage assign = await alice.PutAsJsonAsync(
            "/api/v1/commerce/me/roles",
            new { roles = new[] { "Wholesaler", "Customer" }, defaultRole = "Wholesaler" });
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);

        // Active Wholesaler can save and read business profile changes.
        using (var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/commerce/me/business")
               {
                   Content = JsonContent.Create(new { name = "Harbour Trade", isNotVatRegistered = true })
               })
        {
            request.Headers.Add("X-Active-Role", "Wholesaler");
            using HttpResponseMessage ok = await alice.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        // Switching to Customer immediately refuses business profile writes and reads.
        using (var write = new HttpRequestMessage(HttpMethod.Put, "/api/v1/commerce/me/business")
               {
                   Content = JsonContent.Create(new { name = "Blocked", isNotVatRegistered = true })
               })
        {
            write.Headers.Add("X-Active-Role", "Customer");
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.SendAsync(write)).StatusCode);
        }

        using (var read = new HttpRequestMessage(HttpMethod.Get, "/api/v1/commerce/me/business/changes"))
        {
            read.Headers.Add("X-Active-Role", "Customer");
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.SendAsync(read)).StatusCode);
        }

        // Switching back to Wholesaler immediately works again.
        using (var back = new HttpRequestMessage(HttpMethod.Get, "/api/v1/commerce/me/business/changes"))
        {
            back.Headers.Add("X-Active-Role", "Wholesaler");
            Assert.Equal(HttpStatusCode.OK, (await alice.SendAsync(back)).StatusCode);
        }

        RefusedRequest[] refused = [.. await RefusalRecords.ReadAsync(_connectionString)];
        Assert.Equal(2, refused.Length);
        Assert.All(refused, item => Assert.Equal("alice", item.AccountId));
        Assert.Contains(refused, item => item.Address == "/api/v1/commerce/me/business");
        Assert.Contains(refused, item => item.Address == "/api/v1/commerce/me/business/changes");
    }

    [Theory]
    [InlineData("Salesperson")]
    [InlineData("InvalidRole")]
    [InlineData("1")]
    public async Task Should_RejectUnheldOrMalformedActiveRoleHeaderAndLogIt(string headerValue)
    {
        using HttpClient alice = await SignInAsync("alice", "Ally");
        await alice.PutAsJsonAsync("/api/v1/commerce/me/roles", new { roles = new[] { "Customer" } });

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/commerce/me");
        request.Headers.Add("X-Active-Role", headerValue);
        using HttpResponseMessage response = await alice.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        RefusedRequest recorded = Assert.Single(await RefusalRecords.ReadAsync(_connectionString));
        Assert.Equal("alice", recorded.AccountId);
        Assert.Equal("/api/v1/commerce/me", recorded.Address);
    }

    private async Task<HttpClient> SignInAsync(string account, string displayName)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, $"{account}|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        response.EnsureSuccessStatusCode();
        return client;
    }

    private static string[] ReadRoles(JsonElement profile) =>
        [.. profile.GetProperty("roles").EnumerateArray().Select(role => role.GetString()!)];

    private static async Task<string[]> ErrorsAsync(Task<HttpResponseMessage> call)
    {
        using HttpResponseMessage response = await call;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        return [.. errors.EnumerateObject().Select(error => error.Name).Order(StringComparer.Ordinal)];
    }
}
