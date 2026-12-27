using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CoopMarket.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CoopMarket.Platform.IntegrationTests;

public sealed class CoopMarketApiIntegrationTests
{
    [Fact]
    public async Task Should_ListModulesWithoutSignIn_When_Info()
    {
        await using WebApplicationFactory<CoopMarketApiEntryPoint> factory = ApiFactory.Create(testAuthentication: false);
        using HttpClient client = factory.CreateClient();

        JsonElement info = await client.GetFromJsonAsync<JsonElement>("/api/v1/info");

        Assert.Equal(["Members", "Sharing", "Exchanges", "Alerts", "Moderation", "Commerce", "Catalogue", "Ordering"], info.GetProperty("modules").EnumerateArray().Select(module => module.GetString()));
    }

    [Fact]
    public async Task Should_RequireAuthentication_When_Me()
    {
        await using WebApplicationFactory<CoopMarketApiEntryPoint> factory = ApiFactory.Create(testAuthentication: false);
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Should_ReturnForbidden_When_MeWithoutApiScope()
    {
        await using WebApplicationFactory<CoopMarketApiEntryPoint> factory = ApiFactory.Create();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "alice|profile");

        using HttpResponseMessage response = await client.GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Should_ReturnDistinctRolesAndScopes_When_Me()
    {
        await using WebApplicationFactory<CoopMarketApiEntryPoint> factory = ApiFactory.Create();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "alice|api|SysAdmin+SysAdmin");

        JsonElement me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me");

        Assert.Equal("alice", me.GetProperty("sub").GetString());
        Assert.Equal("alice", me.GetProperty("name").GetString());
        Assert.Equal("SysAdmin", Assert.Single(me.GetProperty("roles").EnumerateArray()).GetString());
        Assert.Equal("api", Assert.Single(me.GetProperty("scopes").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Should_ReturnPublicCacheHeaders_When_PlacesAreRequested()
    {
        await using WebApplicationFactory<CoopMarketApiEntryPoint> factory = ApiFactory.Create(testAuthentication: false);
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/api/v1/places");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("public, max-age=86400", response.Headers.CacheControl?.ToString());
        string[]? places = await response.Content.ReadFromJsonAsync<string[]>();
        Assert.NotNull(places);
        Assert.Equal(675, places.Length);
    }
}
