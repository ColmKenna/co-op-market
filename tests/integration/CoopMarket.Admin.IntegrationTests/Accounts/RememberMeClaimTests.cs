using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using Duende.IdentityServer.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

public sealed class RememberMeClaimTests : IDisposable
{
    private const string Email = "alice@example.com";
    private const string Callback = "https://shop.example/signin-oidc";

    private readonly AccountSite _site = new();

    public void Dispose() => _site.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_TellTheApplicationWhetherToRememberTheMember(bool rememberMe)
    {
        await _site.CreateUserAsync(Email);
        await _site.AddClientAsync(
            new Client
            {
                ClientId = "website",
                AllowedGrantTypes = GrantTypes.Code,
                RequirePkce = false,
                RequireClientSecret = false,
                RedirectUris = { Callback },
                AllowedScopes = { "openid" }
            },
            new Duende.IdentityServer.Models.IdentityResources.OpenId());
        using HttpClient client = _site.CreateClient();

        JsonElement claims = await SignInAsync(client, rememberMe);

        Assert.Equal(rememberMe, claims.TryGetProperty("remember_me", out JsonElement value) && value.GetBoolean());
        // The website needs these to know which sessions have ended.
        Assert.All(["sub", "sid", "auth_time"], name => Assert.True(claims.TryGetProperty(name, out _), name));
    }

    /// <returns>The claims in the identity token that the application receives.</returns>
    private static async Task<JsonElement> SignInAsync(HttpClient client, bool rememberMe)
    {
        using HttpResponseMessage authorize = await client.GetAsync(
            $"/connect/authorize?client_id=website&response_type=code&scope=openid&redirect_uri={Callback}");
        Uri signIn = authorize.Headers.Location!;
        using HttpResponseMessage page = await client.GetAsync(signIn);
        IDocument document = await HtmlTestHelpers.GetDocumentAsync(page);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Username"] = Email,
            ["Input.Password"] = AccountSite.Password,
            ["Input.RememberMe"] = rememberMe.ToString(),
            ["__RequestVerificationToken"] =
                document.QuerySelector<IHtmlInputElement>("input[name=__RequestVerificationToken]")!.Value
        });
        using HttpResponseMessage signedIn = await client.PostAsync(signIn, form);
        using HttpResponseMessage redirect = await client.GetAsync(signedIn.Headers.Location);
        string code = QueryHelpers.ParseQuery(redirect.Headers.Location!.Query)["code"]!;

        using var exchange = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "website", ["code"] = code, ["redirect_uri"] = Callback
        });
        using HttpResponseMessage tokens = await client.PostAsync("/connect/token", exchange);
        using JsonDocument body = JsonDocument.Parse(await tokens.Content.ReadAsStringAsync());
        string payload = body.RootElement.GetProperty("id_token").GetString()!.Split('.')[1];
        using JsonDocument claims = JsonDocument.Parse(WebEncoders.Base64UrlDecode(payload));
        return claims.RootElement.Clone();
    }
}
