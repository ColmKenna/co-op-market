using System.Net;
using System.Security.Claims;
using System.Text.Json;
using AngleSharp.Dom;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using Duende.IdentityServer.Models;
using StandardScopes = Duende.IdentityServer.Models.IdentityResources;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

/// <summary>
///     Verifies that public account and device Razor Pages synchronize document &lt;title&gt;
///     and &lt;h1&gt; across every rendered state via AuthCardHeaderModel.
/// </summary>
public sealed class PublicPageTitleSyncTests : IDisposable
{
    private readonly AccountSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public async Task Should_RenderErrorTitleMatchingHeading_When_ExternalLoginFails()
    {
        _site.ExternalUser = [new Claim(ClaimTypes.NameIdentifier, "unlinked-id"), new Claim(ClaimTypes.Email, "nobody@example.com")];
        using Browser browser = _site.OpenBrowser();

        await browser.OpenAsync("/Account/Login");
        await browser.PressAsync("Continue with Contoso");

        AssertTitleAndHeading(browser, "You are not signed in", "You are not signed in");
    }

    [Fact]
    public async Task Should_SyncTitleAcrossRegistrationLoginAndConfirmEmailStates()
    {
        const string email = "titles@example.com";
        using Browser browser = _site.OpenBrowser();

        // Register form -> EmailSent
        await browser.OpenAsync("/Account/Register");
        AssertTitleAndHeading(browser, "Create an account", "Create an account");

        browser.Tick("I am 18");
        browser.Tick("I agree to the privacy notice");
        await browser.PressAsync(
            "Create account",
            ("Input.FullName", "Alice Byrne"),
            ("Input.DisplayName", "Alice B"),
            ("Input.Email", email),
            ("Input.Password", AccountSite.Password),
            ("Input.ConfirmPassword", AccountSite.Password));
        AssertTitleAndHeading(browser, "Check your email", "Check your email");

        string firstLink = await _site.Mailbox.NextLinkAsync(email);

        // Login form (explicit pageTitle override "Sign in" with visual h1 "Welcome back") -> UnconfirmedEmail
        await browser.OpenAsync("/Account/Login");
        AssertTitleAndHeading(browser, "Sign in", "Welcome back");

        await browser.PressAsync("Sign in", ("Input.Username", email), ("Input.Password", AccountSite.Password));
        AssertTitleAndHeading(browser, "Confirm your email address first", "Confirm your email address first");

        // ResendConfirmation form -> EmailSent
        await browser.OpenAsync("/Account/ResendConfirmation");
        AssertTitleAndHeading(browser, "Confirm your email address", "Confirm your email address");

        _site.EndEmailCooldown();
        await browser.PressAsync("Send a new link", ("Email", email));
        AssertTitleAndHeading(browser, "Check your email", "Check your email");

        string secondLink = await _site.Mailbox.NextLinkAsync(email);

        // ConfirmEmail: LinkRejected (superseded link)
        await browser.OpenAsync(firstLink);
        AssertTitleAndHeading(browser, "Confirm your email address", "Confirm your email address");
        await browser.PressAsync("Confirm email address");
        AssertTitleAndHeading(browser, "This link has expired or been replaced", "This link has expired or been replaced");

        // ConfirmEmail: Ask -> Confirmed -> AlreadyConfirmed
        await browser.OpenAsync(secondLink);
        AssertTitleAndHeading(browser, "Confirm your email address", "Confirm your email address");

        await browser.PressAsync("Confirm email address");
        AssertTitleAndHeading(browser, "Email address confirmed", "Email address confirmed");

        await browser.OpenAsync(secondLink);
        AssertTitleAndHeading(browser, "Already confirmed", "Already confirmed");
    }

    [Fact]
    public async Task Should_SyncTitleAcrossForgotPasswordStates()
    {
        const string email = "forgot-title@example.com";
        await _site.CreateUserAsync(email);
        using Browser browser = _site.OpenBrowser();

        await browser.OpenAsync("/Account/ForgotPassword");
        AssertTitleAndHeading(browser, "Reset your password", "Reset your password");

        await browser.PressAsync("Send link", ("Email", email));
        AssertTitleAndHeading(browser, "Check your email", "Check your email");
    }

    [Fact]
    public async Task Should_SyncTitleAcrossEnableAuthenticatorAndTwoFactorStates()
    {
        const string email = "mfa-title@example.com";
        await _site.CreateUserAsync(email);
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(email);

        await browser.OpenAsync("/Account/Manage/EnableAuthenticator");
        AssertTitleAndHeading(browser, "Turn on two-factor sign-in", "Turn on two-factor sign-in");

        string sharedKey = browser.Page.QuerySelector("p.form-text code")!.TextContent;
        await browser.PressAsync("Turn on", ("Code", Totp.CodeFor(sharedKey)));
        AssertTitleAndHeading(browser, "Two-factor sign-in is on", "Two-factor sign-in is on");

        // TwoFactor page preserves descriptive title "Two-factor sign-in" with visual h1 "Enter your code"
        using Browser secondSession = _site.OpenBrowser();
        await secondSession.SignInAsync(email);
        Assert.StartsWith("/Account/TwoFactor", secondSession.Location);
        AssertTitleAndHeading(secondSession, "Two-factor sign-in", "Enter your code");
    }

    [Fact]
    public async Task Should_SyncTitleAcrossDeviceSignInStates()
    {
        const string email = "device-title@example.com";
        await _site.CreateUserAsync(email);
        await _site.AddClientAsync(
            new Client
            {
                ClientId = "tv-title-test",
                ClientName = "Living room TV",
                AllowedGrantTypes = GrantTypes.DeviceFlow,
                RequireClientSecret = false,
                AllowOfflineAccess = true,
                AllowedScopes = { "openid", "email" }
            },
            new StandardScopes.OpenId(),
            new StandardScopes.Email());

        using HttpClient device = _site.CreateClient();
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(email);

        // Code entry state
        await browser.OpenAsync("/device");
        AssertTitleAndHeading(browser, "Connect a device", "Connect a device");

        // Client confirmation -> Approved
        string firstLink = await RequestDeviceLinkAsync(device, "tv-title-test");
        await browser.OpenAsync(firstLink);
        AssertTitleAndHeading(browser, "Connect Living room TV?", "Connect Living room TV?");

        await browser.PressAsync("Allow");
        AssertTitleAndHeading(browser, "Device connected", "Device connected");

        // Client confirmation -> Denied
        string secondLink = await RequestDeviceLinkAsync(device, "tv-title-test");
        await browser.OpenAsync(secondLink);
        AssertTitleAndHeading(browser, "Connect Living room TV?", "Connect Living room TV?");

        await browser.PressAsync("Deny");
        AssertTitleAndHeading(browser, "Device not connected", "Device not connected");
    }

    private static void AssertTitleAndHeading(Browser browser, string expectedPageTitle, string expectedHeading)
    {
        Assert.Equal($"{expectedPageTitle} - {AdminWebFactory.ApplicationName}", browser.Page.Title);
        IElement[] headings = browser.Page.QuerySelectorAll("h1").ToArray();
        Assert.Single(headings);
        Assert.Equal(expectedHeading, headings[0].TextContent.Trim());
    }

    private static async Task<string> RequestDeviceLinkAsync(HttpClient device, string clientId)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scope"] = "openid email"
        });
        using HttpResponseMessage response = await device.PostAsync("/connect/deviceauthorization", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return new Uri(json.RootElement.GetProperty("verification_uri_complete").GetString()!).PathAndQuery;
    }
}
