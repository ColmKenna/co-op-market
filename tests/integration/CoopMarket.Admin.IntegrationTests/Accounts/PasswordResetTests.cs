using System.Net;
using AngleSharp.Html.Dom;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using Duende.IdentityServer.Models;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

public sealed class PasswordResetTests : IDisposable
{
    private const string Email = "forgetful@example.com";

    private readonly AccountSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public async Task Should_ChangePasswordAndEndEverySession_When_ResetLinkIsUsed()
    {
        const string email = "forgot@example.com";
        const string newPassword = "Different456!";
        await _site.CreateUserAsync(email);
        using Browser signedIn = _site.OpenBrowser();
        await signedIn.SignInAsync(email);
        Assert.StartsWith("/Account/Manage", signedIn.Location);

        using Browser browser = _site.OpenBrowser();
        await RequestResetAsync(browser, email);
        string link = await _site.Mailbox.NextLinkAsync(email);
        await browser.OpenAsync(link);
        await browser.PressAsync("Change password", ("Input.Password", "short"), ("Input.ConfirmPassword", "short"));
        Assert.Contains("Passwords must be at least 8 characters", browser.Text);
        await browser.PressAsync("Change password", ("Input.Password", newPassword), ("Input.ConfirmPassword", newPassword));
        Assert.Equal("/Account/Login", browser.Location);
        Assert.Contains("Your password was changed", browser.Text);

        await signedIn.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Login", signedIn.Location);

        // Refused as soon as it opens.
        await browser.OpenAsync(link);
        Assert.Contains("This link does not work", browser.Text);
        Assert.Contains("Get a new link", browser.Text);

        await browser.SignInAsync(email);
        Assert.Contains("Wrong email or password", browser.Text);
        await browser.SignInAsync(email, newPassword);
        Assert.StartsWith("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_ConfirmTheAddress_When_UnconfirmedUserResetsTheirPassword()
    {
        const string email = "unconfirmed@example.com";
        await _site.CreateUserAsync(email, isConfirmed: false);
        using Browser browser = _site.OpenBrowser();

        await RequestResetAsync(browser, email);
        await browser.OpenAsync(await _site.Mailbox.NextLinkAsync(email));
        await browser.PressAsync("Change password", ("Input.Password", "Different456!"), ("Input.ConfirmPassword", "Different456!"));

        Assert.True((await _site.FindAsync(email))!.EmailConfirmed);
    }

    [Fact]
    public async Task Should_NotConfirmTheAddress_When_ResetLinkIsForged()
    {
        string id = await _site.CreateUserAsync("victim@example.com", isConfirmed: false);
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/ForgotPassword"); // for a form token, as the reset page shows no form
        await browser.PostAsync($"/Account/ResetPassword?userId={id}&code=Zm9yZ2Vk",
            ("Input.Password", "Different456!"), ("Input.ConfirmPassword", "Different456!"));

        Assert.Contains("This link does not work", browser.Text);
        Assert.False((await _site.FindAsync("victim@example.com"))!.EmailConfirmed);
    }

    [Theory]
    [InlineData(59, true)]
    [InlineData(61, false)]
    public async Task Should_AcceptTheLinkForOneHour(int ageInMinutes, bool accepted)
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();
        await RequestResetAsync(browser, Email);
        string link = await _site.Mailbox.NextLinkAsync(Email);

        await browser.OpenAsync(await _site.AgeLinkAsync(
            link, "DataProtectorTokenProvider", TimeSpan.FromMinutes(ageInMinutes)));

        Assert.Equal(accepted, !browser.Text.Contains("This link does not work"));
        Assert.Equal(accepted, browser.Page.QuerySelector("input[name='Input.Password']") is not null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_EndAPauseButNotASuspension_When_PasswordIsReset(bool isSuspended)
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();
        DateTimeOffset end = isSuspended ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow.AddMinutes(14);
        await _site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(Email))!, end));

        await RequestResetAsync(browser, Email);
        await browser.OpenAsync(await _site.Mailbox.NextLinkAsync(Email));
        await browser.PressAsync("Change password", ("Input.Password", "Different456!"), ("Input.ConfirmPassword", "Different456!"));
        await browser.SignInAsync(Email, "Different456!");

        Assert.Equal(!isSuspended, browser.Location == "/Account/Manage");
    }

    [Fact]
    public async Task Should_LeadBackToTheApplication_When_ResetStartedThere()
    {
        await _site.CreateUserAsync(Email);
        await _site.AddClientAsync(
            new Client
            {
                ClientId = "website",
                AllowedGrantTypes = GrantTypes.Code,
                RequirePkce = false,
                RequireClientSecret = false,
                RedirectUris = { "https://shop.example/signin-oidc" },
                InitiateLoginUri = "https://shop.example/Account/Login",
                AllowedScopes = { "openid" }
            },
            new Duende.IdentityServer.Models.IdentityResources.OpenId());
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/connect/authorize?client_id=website&response_type=code&scope=openid" +
                                "&redirect_uri=https://shop.example/signin-oidc");
        await browser.OpenAsync(browser.Page.QuerySelectorAll("a")
            .Single(link => link.TextContent == "Forgot your password?").GetAttribute("href")!);
        await browser.PressAsync("Send link", ("Email", Email));
        string link = await _site.Mailbox.NextLinkAsync(Email);

        using HttpClient client = _site.CreateClient();
        using HttpResponseMessage page = await client.GetAsync(link);
        var form = (IHtmlFormElement)(await HtmlTestHelpers.GetDocumentAsync(page)).QuerySelector("form")!;
        Dictionary<string, string> values = form.Elements.OfType<IHtmlInputElement>().ToDictionary(input => input.Name!, input => input.Value);
        values["Input.Password"] = values["Input.ConfirmPassword"] = "Different456!";
        using HttpResponseMessage response = await client.PostAsync(link, new FormUrlEncodedContent(values));

        Assert.Equal("https://shop.example/Account/Login", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Should_AnswerInTheSameWayAndSendNothing_When_ForgottenAddressIsUnknown()
    {
        await _site.CreateUserAsync("known@example.com");
        using Browser browser = _site.OpenBrowser();

        await RequestResetAsync(browser, "unknown@example.com");
        string answer = browser.Text.Replace("unknown@example.com", "");
        await RequestResetAsync(browser, "known@example.com");

        Assert.Equal(answer, browser.Text.Replace("known@example.com", ""));
        Assert.Equal("known@example.com", (await _site.Mailbox.NextAsync()).To);
        Assert.True(_site.Mailbox.IsEmpty);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    public async Task Should_GoHome_When_ReturnUrlIsNotOurs(string returnUrl)
    {
        await _site.CreateUserAsync("user@example.com");
        using Browser browser = _site.OpenBrowser();

        await browser.SignInAsync("user@example.com", returnUrl: returnUrl);

        // The home page sends a user who is not an administrator to their account.
        Assert.Equal("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_HideRegistrationAndReset_When_TheyAreOff()
    {
        using var site = new AccountSite(("Accounts:AllowRegistration", "false"), ("Email:Host", ""));
        using Browser browser = site.OpenBrowser();

        await browser.OpenAsync("/Account/Login");

        Assert.DoesNotContain("Forgot your password?", browser.Text);
        Assert.DoesNotContain("Create an account", browser.Text);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusOfAsync("/Account/Register"));
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusOfAsync("/Account/ResendConfirmation"));
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusOfAsync("/Account/ForgotPassword"));
    }

    [Fact]
    public void Should_RefuseToStart_When_RegistrationHasNoEmailServer()
    {
        using var site = new AccountSite(("Email:Host", ""));
        Exception error = Assert.ThrowsAny<Exception>(() => site.OpenBrowser());
        Assert.Contains("Accounts:AllowRegistration needs an email server", error.ToString());
    }

    private static async Task RequestResetAsync(Browser browser, string email)
    {
        await browser.OpenAsync("/Account/ForgotPassword");
        await browser.PressAsync("Send link", ("Email", email));
        Assert.Contains("Check your email", browser.Text);
    }
}
