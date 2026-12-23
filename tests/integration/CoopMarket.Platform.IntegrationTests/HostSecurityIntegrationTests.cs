using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using CoopMarket.Api;
using CoopMarket.Spa.Bff;
using CoopMarket.Web;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>
///     Verifies that <c>CoopMarket.Web</c>, <c>CoopMarket.Spa.Bff</c>, and <c>CoopMarket.Api</c> enforce fail-closed
///     <c>AllowedHosts</c> validation outside <c>Development</c> and <c>Testing</c> and reject plain
///     HTTP requests with untrusted <c>Host</c> headers with <c>400 Bad Request</c> before
///     <c>UseHttpsRedirection()</c> runs.
/// </summary>
public sealed class HostSecurityIntegrationTests
{
    public static TheoryData<string, string?> InvalidAllowedHostsCases => new()
    {
        { "Production", null },
        { "Production", "" },
        { "Production", "   " },
        { "Production", "*" },
        { "Production", "coopmarket.example.com;*" },
        { "Production", "*.example.com" },
        { "Staging", "" },
        { "Staging", "*" }
    };

    [Fact]
    public async Task CoopMarketWeb_PlainHttpRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect() =>
        await AssertPlainHttpHostFilteringAsync<CoopMarketWebEntryPoint>("/");

    [Fact]
    public async Task CoopMarketSpaBff_PlainHttpRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect() =>
        await AssertPlainHttpHostFilteringAsync<CoopMarketSpaBffEntryPoint>("/");

    [Fact]
    public async Task CoopMarketApi_PlainHttpRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect() =>
        await AssertPlainHttpHostFilteringAsync<CoopMarketApiEntryPoint>("/");

    [Theory]
    [MemberData(nameof(InvalidAllowedHostsCases))]
    public async Task CoopMarketWeb_OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string? allowedHosts) =>
        await AssertStartupFailsForInvalidAllowedHostsAsync<CoopMarketWebEntryPoint>(environmentName, allowedHosts);

    [Theory]
    [MemberData(nameof(InvalidAllowedHostsCases))]
    public async Task CoopMarketSpaBff_OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string? allowedHosts) =>
        await AssertStartupFailsForInvalidAllowedHostsAsync<CoopMarketSpaBffEntryPoint>(environmentName, allowedHosts);

    [Theory]
    [MemberData(nameof(InvalidAllowedHostsCases))]
    public async Task CoopMarketApi_OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string? allowedHosts) =>
        await AssertStartupFailsForInvalidAllowedHostsAsync<CoopMarketApiEntryPoint>(environmentName, allowedHosts);

    [Fact]
    public async Task CoopMarketWeb_ProductionWithExplicitAllowedHosts_StartsAndRejectsUntrustedHost() =>
        await AssertProductionExplicitAllowedHostsAsync<CoopMarketWebEntryPoint>("web.example.com");

    [Fact]
    public async Task CoopMarketSpaBff_ProductionWithExplicitAllowedHosts_StartsAndRejectsUntrustedHost() =>
        await AssertProductionExplicitAllowedHostsAsync<CoopMarketSpaBffEntryPoint>("app.example.com");

    [Fact]
    public async Task CoopMarketApi_ProductionWithExplicitAllowedHosts_StartsAndRejectsUntrustedHost() =>
        await AssertProductionExplicitAllowedHostsAsync<CoopMarketApiEntryPoint>("api.example.com");

    private static async Task AssertPlainHttpHostFilteringAsync<TEntryPoint>(string path)
        where TEntryPoint : class
    {
        await using WebApplicationFactory<TEntryPoint> factory = new WebApplicationFactory<TEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("SpaDevServer:Enabled", "false");
                builder.UseSqliteOrderingDatabase();
                builder.ConfigureServices(services =>
                {
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                });
            });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost")
        });

        // Baseline: a trusted localhost plain-HTTP request redirects to https://localhost/.
        using (HttpResponseMessage trustedResponse = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.TemporaryRedirect, trustedResponse.StatusCode);
            Assert.Equal($"https://localhost{path}", trustedResponse.Headers.Location?.ToString());
        }

        // Untrusted Host header must be rejected by HostFilteringMiddleware before UseHttpsRedirection.
        using var forgedRequest = new HttpRequestMessage(HttpMethod.Get, path);
        forgedRequest.Headers.Host = "example.com";

        using HttpResponseMessage forgedResponse = await client.SendAsync(forgedRequest);
        string body = await forgedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Null(forgedResponse.Headers.Location);
        Assert.DoesNotContain("example.com", body, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertStartupFailsForInvalidAllowedHostsAsync<TEntryPoint>(
        string environmentName,
        string? allowedHosts)
        where TEntryPoint : class
    {
        await using WebApplicationFactory<TEntryPoint> factory = new WebApplicationFactory<TEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environmentName);
                builder.UseSetting("SpaDevServer:Enabled", "false");
                builder.UseSqliteOrderingDatabase();
                if (allowedHosts is not null)
                    builder.UseSetting("AllowedHosts", allowedHosts);
            });

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            await client.GetAsync("/");
        });

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    private static async Task AssertProductionExplicitAllowedHostsAsync<TEntryPoint>(string allowedHost)
        where TEntryPoint : class
    {
        await using WebApplicationFactory<TEntryPoint> factory = new WebApplicationFactory<TEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("SpaDevServer:Enabled", "false");
                builder.UseSqliteOrderingDatabase();
                builder.UseSetting("AllowedHosts", allowedHost);
                builder.ConfigureServices(services =>
                {
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                });
            });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri($"http://{allowedHost}")
        });

        using (HttpResponseMessage trustedResponse = await client.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.TemporaryRedirect, trustedResponse.StatusCode);
            Assert.Equal($"https://{allowedHost}/", trustedResponse.Headers.Location?.ToString());
        }

        using var forgedRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        forgedRequest.Headers.Host = "example.com";

        using HttpResponseMessage forgedResponse = await client.SendAsync(forgedRequest);
        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Null(forgedResponse.Headers.Location);
    }
}
