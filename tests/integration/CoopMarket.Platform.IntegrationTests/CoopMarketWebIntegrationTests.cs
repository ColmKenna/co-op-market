using System.Net;
using CoopMarket.Web;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Platform.IntegrationTests;

public sealed class CoopMarketWebIntegrationTests
{
    [Fact]
    public async Task Should_OfferSignInWithoutCallingTheApi_When_HomePageIsAnonymous()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        string html = await GetHomePageAsync(api, signedIn: false);

        Assert.Contains("<title>Home - coop-market</title>", html);
        Assert.Contains("<h1>Welcome to coop-market</h1>", html);
        Assert.Contains(">Sign in</a>", html);
        Assert.DoesNotContain("Sign out", html);
        Assert.Equal(0, api.Requests);
    }

    [Fact]
    public async Task Should_GreetTheUserByName_When_SignedIn()
    {
        using var api = new StubApi(HttpStatusCode.OK, """{"sub":"alice"}""");
        string html = await GetHomePageAsync(api, signedIn: true);

        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.Contains("Sign out", html);
        Assert.DoesNotContain("role=\"alert\"", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task Should_StillRenderAndSaySo_When_TheApiFails(HttpStatusCode? status)
    {
        using var api = new StubApi(status, "");
        string html = await GetHomePageAsync(api, signedIn: true);

        Assert.Contains("<h1>Welcome, alice</h1>", html);
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("Sign out", html);
    }

    [Fact]
    public async Task Should_RenderAccessibilityPrimitives_When_HomePage()
    {
        using var api = new StubApi(HttpStatusCode.OK, "{}");
        string html = await GetHomePageAsync(api, signedIn: false);

        Assert.Contains("<a class=\"skip-link\" href=\"#main-content\">Skip to main content</a>", html);
        Assert.Contains("<main id=\"main-content\" class=\"container main-content\" tabindex=\"-1\">", html);
        Assert.Contains("<nav class=\"nav-links\" aria-label=\"Primary\">", html);
        Assert.Matches("<a[^>]*aria-current=\"page\"[^>]*>Home</a>", html);
    }

    private static async Task<string> GetHomePageAsync(StubApi api, bool signedIn)
    {
        await using WebApplicationFactory<CoopMarketWebEntryPoint> factory =
            new WebApplicationFactory<CoopMarketWebEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseTestAuthentication();
                builder.ConfigureTestServices(services => services
                    .AddHttpClient<CoopMarketApiClient>()
                    .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                    .ConfigurePrimaryHttpMessageHandler(() => api));
            });
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        if (signedIn)
            client.DefaultRequestHeaders.Authorization = new(TestAuthHandler.SchemeName, "alice|api");

        using HttpResponseMessage response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>Answers <c>/api/v1/me</c>, or fails to connect when there is no status.</summary>
    private sealed class StubApi(HttpStatusCode? status, string json) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("/api/v1/me", request.RequestUri?.AbsolutePath);
            return status is null
                ? throw new HttpRequestException()
                : Task.FromResult(new HttpResponseMessage(status.Value)
                {
                    Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
                });
        }
    }
}
