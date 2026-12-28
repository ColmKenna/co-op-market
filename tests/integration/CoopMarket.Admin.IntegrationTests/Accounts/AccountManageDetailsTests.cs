using System.Net;
using System.Security.Claims;
using AngleSharp.Dom;
using CoopMarket.Accounts;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Data;
using CoopMarket.Email;
using Duende.IdentityServer.Models;
using Microsoft.AspNetCore.Identity;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

/// <summary>Covers US-058 account details management: full name, confirmed email change, and password change.</summary>
public sealed class AccountManageDetailsTests : IAsyncLifetime
{
    private const string Email = "alice@example.com";
    private readonly AccountSite _site = new();

    public Task InitializeAsync() => _site.WithUsersAsync(async users =>
    {
        var user = new ApplicationUser
        {
            UserName = Email,
            Email = Email,
            EmailConfirmed = true,
            FullName = "Alice Byrne"
        };
        Assert.True((await users.CreateAsync(user, AccountSite.Password)).Succeeded);
        Assert.True((await users.AddClaimAsync(user, new Claim("name", "Alice Byrne"))).Succeeded);
        return user.Id;
    });

    public Task DisposeAsync()
    {
        _site.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Should_UpdateFullNameAndNameClaim_AndValidateBounds()
    {
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        Assert.Equal("Alice Byrne", browser.Page.QuerySelector("#FullName")?.GetAttribute("value"));

        // Blank full name is rejected with aria-invalid and error link.
        await browser.PressAsync("Save full name", ("FullName", "   "));
        AssertInvalidInput(browser, "#FullName", "full-name-error", "Enter a full name of 1 to 100 characters.");

        // Overlong full name is rejected.
        await browser.PressAsync("Save full name", ("FullName", new string('A', 101)));
        AssertInvalidInput(browser, "#FullName", "full-name-error", "Enter a full name of 1 to 100 characters.");

        // Valid full name updates user, normalized full name, and the name claim.
        await browser.PressAsync("Save full name", ("FullName", "  Alice O'Connor  "));
        Assert.Contains("Your name was updated.", browser.Text);
        Assert.Equal("Alice O'Connor", browser.Page.QuerySelector("#FullName")?.GetAttribute("value"));

        ApplicationUser saved = (await _site.FindAsync(Email))!;
        Assert.Equal("Alice O'Connor", saved.FullName);
        Assert.Equal("ALICE O'CONNOR", saved.NormalizedFullName);
        IList<Claim> claims = await _site.WithUsersAsync(users => users.GetClaimsAsync(saved));
        Claim nameClaim = Assert.Single(claims, claim => claim.Type == "name");
        Assert.Equal("Alice O'Connor", nameClaim.Value);
    }

    [Fact]
    public async Task Should_RequireConfirmationBeforeEmailChangeTakesEffect_NotifyOldAddress_AndRevokeOldSessions()
    {
        const string newEmail = "alice.new@example.com";
        using Browser browser = _site.OpenBrowser();
        using Browser otherSession = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        await otherSession.SignInAsync(Email);

        // Request email change: account email stays unchanged until confirmed.
        await browser.PressAsync("Change email address", ("NewEmail", newEmail));
        Assert.Contains($"Check {newEmail} for a confirmation link.", browser.Text);
        Assert.NotNull(await _site.FindAsync(Email));
        Assert.Null(await _site.FindAsync(newEmail));

        string link = await _site.Mailbox.NextLinkAsync(newEmail);

        // GET does not apply the change (safe against email scanners).
        using Browser confirmer = _site.OpenBrowser();
        await confirmer.OpenAsync(link);
        AssertTitleAndHeading(confirmer, "Confirm your new email address", "Confirm your new email address");
        Assert.NotNull(await _site.FindAsync(Email));
        Assert.Null(await _site.FindAsync(newEmail));

        // POST applies the change, revokes existing sessions, and sends a notice to the old address without the new address.
        await confirmer.PressAsync("Confirm new email address");
        AssertTitleAndHeading(confirmer, "New email address confirmed", "New email address confirmed");

        EmailMessage notice = await _site.Mailbox.NextAsync();
        Assert.Equal(Email, notice.To);
        Assert.Contains("was changed", notice.Subject);
        Assert.DoesNotContain(newEmail, notice.Body);

        ApplicationUser updated = (await _site.FindAsync(newEmail))!;
        Assert.Equal(newEmail, updated.Email);
        Assert.Equal(newEmail, updated.UserName);
        Assert.Null(await _site.FindAsync(Email));

        await otherSession.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Login", otherSession.Location);

        // Reopening the link shows Already confirmed.
        await confirmer.OpenAsync(link);
        AssertTitleAndHeading(confirmer, "Already confirmed", "Already confirmed");

        // Old address no longer signs in; new address works.
        using Browser signIn = _site.OpenBrowser();
        await signIn.SignInAsync(Email);
        Assert.Contains("Wrong email or password", signIn.Text);
        await signIn.SignInAsync(newEmail);
        Assert.StartsWith("/Account/Manage", signIn.Location);
    }

    [Fact]
    public async Task Should_NotRevealWhenTargetEmailIsAlreadyInUse()
    {
        const string takenEmail = "bob@example.com";
        await _site.CreateUserAsync(takenEmail);

        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);

        await browser.PressAsync("Change email address", ("NewEmail", "fresh@example.com"));
        string availableStatus = browser.Page.QuerySelector("[role='status']")!.TextContent
            .Replace("fresh@example.com", "", StringComparison.Ordinal);
        _ = await _site.Mailbox.NextAsync();

        await browser.PressAsync("Change email address", ("NewEmail", takenEmail));
        string takenStatus = browser.Page.QuerySelector("[role='status']")!.TextContent
            .Replace(takenEmail, "", StringComparison.Ordinal);

        Assert.Equal(availableStatus, takenStatus);
        EmailMessage warning = await _site.Mailbox.NextAsync();
        Assert.Equal(takenEmail, warning.To);
        Assert.Contains("already have", warning.Subject);
        Assert.NotNull(await _site.FindAsync(Email));
    }

    [Fact]
    public async Task Should_RejectInvalidCurrentExpiredAndCollidingEmailChanges()
    {
        const string newEmail = "late@example.com";
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);

        // Invalid and same email show inline validation errors.
        await browser.PressAsync("Change email address", ("NewEmail", "not-an-email"));
        AssertInvalidInput(browser, "#NewEmail", "new-email-error", "Enter a valid email address.");

        await browser.PressAsync("Change email address", ("NewEmail", Email));
        AssertInvalidInput(browser, "#NewEmail", "new-email-error", "Enter a different email address.");

        // Request valid change, then age token past 24 hours.
        await browser.PressAsync("Change email address", ("NewEmail", newEmail));
        string link = await _site.Mailbox.NextLinkAsync(newEmail);
        string expiredLink = await _site.AgeLinkAsync(
            link, EmailConfirmationTokenProvider.ProviderName, TimeSpan.FromHours(25));

        using Browser confirmer = _site.OpenBrowser();
        await confirmer.OpenAsync(expiredLink);
        await confirmer.PressAsync("Confirm new email address");
        AssertTitleAndHeading(confirmer, "This link has expired or been replaced", "This link has expired or been replaced");
        Assert.NotNull(await _site.FindAsync(Email));
        Assert.Null(await _site.FindAsync(newEmail));

        // Collision race: another account takes the email before confirmation.
        _site.EndEmailCooldown();
        await browser.PressAsync("Change email address", ("NewEmail", "race@example.com"));
        string raceLink = await _site.Mailbox.NextLinkAsync("race@example.com");
        await _site.CreateUserAsync("race@example.com");

        await confirmer.OpenAsync(raceLink);
        await confirmer.PressAsync("Confirm new email address");
        AssertTitleAndHeading(confirmer, "This link has expired or been replaced", "This link has expired or been replaced");
        Assert.NotNull(await _site.FindAsync(Email));
    }

    [Fact]
    public async Task Should_RequireCurrentPassword_EnforceLockout_AndNotifyOnChange()
    {
        const string newPassword = "UpdatedPassword456!";
        using Browser browser = _site.OpenBrowser();
        using Browser otherSession = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        await otherSession.SignInAsync(Email);

        IElement hint = Assert.Single(browser.Page.QuerySelectorAll("small#new-password-policy-help.form-text"));
        Assert.Contains("At least 8 characters", hint.TextContent);
        Assert.Contains("a number", hint.TextContent);
        Assert.Contains("a symbol", hint.TextContent);
        Assert.Equal("new-password-policy-help", browser.Page.QuerySelector("#NewPassword")?.GetAttribute("aria-describedby"));

        // Blank current password / mismatch rejected.
        await browser.PressAsync(
            "Change password",
            ("CurrentPassword", ""),
            ("NewPassword", newPassword),
            ("ConfirmNewPassword", "Different123!"));
        AssertInvalidInput(browser, "#CurrentPassword", "current-password-error", "Enter your current password.");
        AssertInvalidInput(browser, "#ConfirmNewPassword", "confirm-new-password-error", "The passwords do not match.");

        // Weak new password rejected.
        await browser.PressAsync(
            "Change password",
            ("CurrentPassword", AccountSite.Password),
            ("NewPassword", "short"),
            ("ConfirmNewPassword", "short"));
        AssertInvalidInput(browser, "#NewPassword", "new-password-error", "Passwords must be at least 8 characters");
        Assert.Equal("new-password-policy-help new-password-error",
            browser.Page.QuerySelector("#NewPassword")?.GetAttribute("aria-describedby"));

        // Wrong current password rejected; valid change succeeds, keeps this browser signed in, ends other session, and emails notice.
        await browser.PressAsync(
            "Change password",
            ("CurrentPassword", "WrongPassword1!"),
            ("NewPassword", newPassword),
            ("ConfirmNewPassword", newPassword));
        AssertInvalidInput(browser, "#CurrentPassword", "current-password-error", "That password did not work");

        await browser.PressAsync(
            "Change password",
            ("CurrentPassword", AccountSite.Password),
            ("NewPassword", newPassword),
            ("ConfirmNewPassword", newPassword));
        Assert.Contains("Your password was changed.", browser.Text);

        EmailMessage notice = await _site.Mailbox.NextAsync();
        Assert.Equal(Email, notice.To);
        Assert.Contains("password was changed", notice.Subject);

        await browser.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Manage", browser.Location);
        await otherSession.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Login", otherSession.Location);

        using Browser fresh = _site.OpenBrowser();
        await fresh.SignInAsync(Email, AccountSite.Password);
        Assert.Contains("Wrong email or password", fresh.Text);
        await fresh.SignInAsync(Email, newPassword);
        Assert.StartsWith("/Account/Manage", fresh.Location);
    }

    [Fact]
    public async Task Should_HidePasswordForm_ForExternalOnlyAccount()
    {
        const string bob = "bob.external@example.com";
        await _site.WithUsersAsync(async users =>
        {
            var user = new ApplicationUser { UserName = bob, Email = bob, EmailConfirmed = true };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            return await users.AddLoginAsync(user, new UserLoginInfo(AccountSite.Provider, "bob-ext", "Contoso"));
        });
        _site.ExternalUser = [new Claim("sub", "bob-ext"), new Claim("email", bob), new Claim("email_verified", "true")];

        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/Login?returnUrl=%2FAccount%2FManage");
        await browser.PressAsync("Continue with Contoso");

        Assert.Contains("don't have a password set", browser.Text);
        Assert.Null(browser.Page.QuerySelector("#CurrentPassword"));
        Assert.Null(browser.Page.QuerySelector("#new-password-policy-help"));
    }

    [Fact]
    public async Task Should_ShowBackLinkOnlyForRegisteredClientAndLocalReturnPage()
    {
        await _site.AddClientAsync(
            new Client
            {
                ClientId = "coopmarket-web",
                ClientName = "coop-market",
                AllowedGrantTypes = GrantTypes.Code,
                RequireClientSecret = false,
                RedirectUris = { "https://localhost:7203/signin-oidc" },
                InitiateLoginUri = "https://localhost:7203/Account/Login",
                AllowedScopes = { "openid" }
            },
            new Duende.IdentityServer.Models.IdentityResources.OpenId());

        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);

        await browser.OpenAsync("/Account/Manage?client=coopmarket-web&returnPage=%2Faccount%2Fsettings");
        IElement? backLink = browser.Page.QuerySelector("a[href='https://localhost:7203/account/settings']");
        Assert.NotNull(backLink);
        Assert.Contains("Back to coop-market", backLink!.TextContent);

        // Preserve return link across name update redirect.
        await browser.PressAsync("Save full name", ("FullName", "Alice Updated"));
        Assert.NotNull(browser.Page.QuerySelector("a[href='https://localhost:7203/account/settings']"));

        // Unregistered client shows no back link.
        await browser.OpenAsync("/Account/Manage?client=unknown&returnPage=%2Faccount%2Fsettings");
        Assert.DoesNotContain("Back to ", browser.Text);

        // External returnPage falls back to client root, never off-site.
        await browser.OpenAsync("/Account/Manage?client=coopmarket-web&returnPage=https%3A%2F%2Fevil.example%2F");
        Assert.Null(browser.Page.QuerySelector("a[href*='evil.example']"));
    }

    private static void AssertInvalidInput(Browser browser, string selector, string errorId, string expectedMessage)
    {
        IElement input = browser.Page.QuerySelector(selector)!;
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Contains(errorId, input.GetAttribute("aria-describedby") ?? string.Empty);
        Assert.Contains(expectedMessage, browser.Page.GetElementById(errorId)?.TextContent ?? string.Empty);
    }

    private static void AssertTitleAndHeading(Browser browser, string expectedPageTitle, string expectedHeading)
    {
        Assert.Equal($"{expectedPageTitle} - {AdminWebFactory.ApplicationName}", browser.Page.Title);
        IElement[] headings = browser.Page.QuerySelectorAll("h1").ToArray();
        Assert.Single(headings);
        Assert.Equal(expectedHeading, headings[0].TextContent.Trim());
    }
}
