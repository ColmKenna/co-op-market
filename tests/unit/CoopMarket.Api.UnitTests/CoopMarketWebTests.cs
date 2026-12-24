using System.Net;
using CoopMarket.Web.Pages.Account;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CoopMarket.Api.UnitTests;

public sealed class CoopMarketWebTests
{
    [Theory]
    [InlineData("/Account/Profile", "/Account/Profile")]
    [InlineData(null, "/")]
    [InlineData("https://example.com", "/")]
    [InlineData("//example.com", "/")]
    public void Should_ChallengeWithLocalRedirect_When_Login(string? url, string expected)
    {
        var model = new LoginModel { Url = new UrlHelper(new ActionContext { RouteData = new Microsoft.AspNetCore.Routing.RouteData() }) };
        var result = Assert.IsType<ChallengeResult>(model.OnGet(url));
        Assert.Equal("OpenIdConnect", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal(expected, result.Properties!.RedirectUri);
    }

    [Fact]
    public void Should_AskTheSignInServerForItsForm_When_Register()
    {
        var result = Assert.IsType<ChallengeResult>(new RegisterModel().OnGet());
        Assert.Equal("OpenIdConnect", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal("create", result.Properties!.GetParameter<string>("prompt"));
        Assert.Equal("/", result.Properties.RedirectUri);
    }

    [Fact]
    public void Should_SignOutBothSchemesAndReturnHome_When_Logout()
    {
        var result = Assert.IsType<SignOutResult>(new LogoutModel().OnPost());
        Assert.Equal(["Cookies", "OpenIdConnect"], result.AuthenticationSchemes);
        Assert.Equal("/", result.Properties!.RedirectUri);
    }

    [Theory]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    [InlineData("status")]
    [InlineData("null")]
    public async Task Should_ReturnNoProfile_When_TheApiGivesNone(string failure)
    {
        using var http = Client(_ => failure switch
        {
            "unreachable" => throw new HttpRequestException(),
            "timeout" => throw new TaskCanceledException(),
            "status" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null") }
        });

        Assert.Null((await new CoopMarketApiClient(http).EnsureOwnProfileAsync("Ally", CancellationToken.None)).Value);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var http = Client(_ => throw new OperationCanceledException(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new CoopMarketApiClient(http).EnsureOwnProfileAsync("Ally", cts.Token));
    }

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond)) { BaseAddress = new Uri("https://coopmarket.test") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
