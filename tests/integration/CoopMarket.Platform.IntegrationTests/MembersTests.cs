using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using CoopMarket.Modules;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

[Collection(SqlServerCollection.Name)]
public sealed class MembersTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly WebApplicationFactory<CoopMarketApiEntryPoint> _factory;

    public MembersTests(SqlServerFixture sqlServer)
    {
        _connectionString = sqlServer.ConnectionStringFor($"CoopMarket_{Guid.NewGuid():N}");
        _factory = new WebApplicationFactory<CoopMarketApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Verification:EvidenceKey", ApiFactory.EvidenceKey);
            builder.UseSetting("AccountDeletion:ClientSecret", "only for tests");
            builder.UseSetting(
                $"ConnectionStrings:{ModuleDatabaseExtensions.ConnectionName}",
                _connectionString);
            builder.UseTestAuthentication();
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await using var db = new MembersDbContext(
            new DbContextOptionsBuilder<MembersDbContext>().UseSqlServer(_connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_KeepTheFirstProfile_When_RequestIsRepeated()
    {
        JsonElement first = await CreateProfileAsync("alice", "  Ally  ");
        JsonElement second = await CreateProfileAsync("alice", "Someone else");

        Assert.Equal("Ally", first.GetProperty("displayName").GetString());
        Assert.Equal(first.GetRawText(), second.GetRawText());
    }

    [Fact]
    public async Task Should_MakeOneProfile_When_RequestsArriveTogether()
    {
        JsonElement[] profiles = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => CreateProfileAsync("alice", "Ally")));

        Assert.Single(profiles.Select(profile => profile.GetProperty("id").GetGuid()).Distinct());
        Assert.Equal(1, await WithDatabaseAsync(db => db.Members.CountAsync()));
    }

    [Fact]
    public async Task Should_KeepAccountsApart_When_IdsDifferOnlyInCase()
    {
        JsonElement lower = await CreateProfileAsync("alice", "Ally");
        JsonElement upper = await CreateProfileAsync("ALICE", "Alicia");

        Assert.NotEqual(lower.GetProperty("id").GetGuid(), upper.GetProperty("id").GetGuid());
        Assert.Equal("Alicia", upper.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Should_ShowOnlyPublicDetails_When_AnotherMemberAsks()
    {
        JsonElement created = await CreateProfileAsync("alice", "Ally");
        using HttpClient bob = ClientFor("bob|api");

        JsonElement seen = await bob.GetFromJsonAsync<JsonElement>($"/api/v1/members/{created.GetProperty("id").GetGuid()}");

        // The account ID stays private as well.
        Assert.Equal(
            [
                "id", "displayName", "joinedAtUtc", "area", "isYou", "distanceKm", "verification", "isVerificationPending", "isSuspended",
                "canSuspend", "isCommunityChampion", "canManageChampion", "vouches", "isBlockedByYou"
            ],
            seen.EnumerateObject().Select(property => property.Name));
        Assert.Equal("Ally", seen.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Should_ShowTheChosenPlace_When_TheMemberSetsTheirLocation()
    {
        JsonElement created = await CreateProfileAsync("alice", "Ally");
        Assert.Equal(JsonValueKind.Null, created.GetProperty("area").ValueKind);
        using HttpClient alice = ClientFor("alice|api");
        using HttpClient bob = ClientFor("bob|api");

        foreach ((string place, HttpStatusCode expected) in new[]
                 {
                     ("mullingar, co. westmeath", HttpStatusCode.OK),
                     ("1 Main Street, Mullingar", HttpStatusCode.BadRequest)
                 })
        {
            using HttpResponseMessage response = await alice.PutAsJsonAsync("/api/v1/members/me/area", new { place });
            Assert.Equal(expected, response.StatusCode);
        }

        string profile = $"/api/v1/members/{created.GetProperty("id").GetGuid()}";
        JsonElement own = await alice.GetFromJsonAsync<JsonElement>(profile);
        JsonElement seen = await bob.GetFromJsonAsync<JsonElement>(profile);
        Assert.Equal("Mullingar, Co. Westmeath", seen.GetProperty("area").GetString());
        Assert.True(own.GetProperty("isYou").GetBoolean());
        Assert.False(seen.GetProperty("isYou").GetBoolean());
    }

    [Theory]
    [InlineData("alice|api", HttpStatusCode.NotFound)] // no profile
    [InlineData("|api", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Should_NotSetALocation_When_ThereIsNoProfile(string? user, HttpStatusCode expected)
    {
        using HttpClient client = ClientFor(user);
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me/area", new { place = "Cork" });
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("alice|api", HttpStatusCode.NotFound)]
    [InlineData("alice|profile", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Should_RefuseToShowAProfile(string? user, HttpStatusCode expected)
    {
        using HttpClient client = ClientFor(user);
        using HttpResponseMessage response = await client.GetAsync($"/api/v1/members/{Guid.NewGuid()}");
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("alice|api", null, HttpStatusCode.BadRequest)]
    [InlineData("alice|api", "   ", HttpStatusCode.BadRequest)]
    [InlineData("alice|api", "123456789012345678901234567890123456789012345678901", HttpStatusCode.BadRequest)]
    [InlineData("|api", "Ally", HttpStatusCode.Forbidden)] // an application's own token
    [InlineData("alice|profile", "Ally", HttpStatusCode.Forbidden)]
    [InlineData(null, "Ally", HttpStatusCode.Unauthorized)]
    public async Task Should_CreateNothing_When_RequestIsRefused(string? user, string? displayName, HttpStatusCode expected)
    {
        using HttpClient client = ClientFor(user);

        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, await WithDatabaseAsync(db => db.Members.CountAsync()));
    }

    private async Task<JsonElement> CreateProfileAsync(string account, string displayName)
    {
        using HttpClient client = ClientFor(account + "|api");
        using HttpResponseMessage response = await client.PutAsJsonAsync("/api/v1/members/me", new { displayName });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private HttpClient ClientFor(string? user)
    {
        HttpClient client = _factory.CreateClient();
        if (user is not null)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, user);
        return client;
    }

    private async Task<T> WithDatabaseAsync<T>(Func<MembersDbContext, Task<T>> action)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<MembersDbContext>());
    }
}
