using System.Security.Claims;
using CoopMarket.Data;
using CoopMarket.Email;
using Microsoft.AspNetCore.Identity;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

public sealed class TwoFactorAndExternalLoginTests : IAsyncLifetime
{
    private const string Email = "alice@example.com";
    private readonly AccountSite _site = new();

    public Task InitializeAsync() => _site.CreateUserAsync(Email);

    public Task DisposeAsync()
    {
        _site.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Should_AskForACodeAtSignIn_When_TwoFactorIsOn()
    {
        using Browser browser = _site.OpenBrowser();
        using Browser otherSession = _site.OpenBrowser();
        await otherSession.SignInAsync(Email);
        (string key, string[] recoveryCodes) = await TurnOnTwoFactorAsync(browser);
        Assert.Equal(10, recoveryCodes.Length);

        // This browser stays signed in, and other sessions end.
        await browser.OpenAsync("/Account/Manage");
        Assert.Contains("You have 10 recovery codes left", browser.Text);
        await otherSession.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Login", otherSession.Location);

        await otherSession.SignInAsync(Email, returnUrl: "/Account/Manage?from=client");
        Assert.StartsWith("/Account/TwoFactor", otherSession.Location);
        await otherSession.PressAsync("Sign in", ("Code", Totp.WrongCodeFor(key)));
        Assert.Contains("That code did not work", otherSession.Text);
        string code = Totp.CodeFor(key);
        await otherSession.PressAsync("Sign in", ("Code", $"{code[..3]} {code[3..]}"));
        Assert.Equal("/Account/Manage?from=client", otherSession.Location);
    }

    [Fact]
    public async Task Should_AcceptEachRecoveryCodeOnce()
    {
        using Browser browser = _site.OpenBrowser();
        (_, string[] recoveryCodes) = await TurnOnTwoFactorAsync(browser);

        using Browser first = _site.OpenBrowser();
        await first.SignInAsync(Email);
        await first.PressAsync("Sign in", ("Code", recoveryCodes[0].ToLowerInvariant()));
        Assert.Contains("You have 9 recovery codes left", first.Text);

        using Browser second = _site.OpenBrowser();
        await second.SignInAsync(Email);
        await second.PressAsync("Sign in", ("Code", recoveryCodes[0]));
        Assert.Contains("That code did not work", second.Text);
    }

    [Fact]
    public async Task Should_RefuseEvenAGoodRecoveryCode_When_AccountIsLocked()
    {
        using Browser browser = _site.OpenBrowser();
        (_, string[] recoveryCodes) = await TurnOnTwoFactorAsync(browser);
        using Browser other = _site.OpenBrowser();
        await other.SignInAsync(Email);
        await _site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(Email))!, DateTimeOffset.MaxValue));

        await other.PressAsync("Sign in", ("Code", recoveryCodes[0]));

        Assert.Contains("Too many attempts", other.Text);
    }

    [Fact]
    public async Task Should_LockTheAccount_When_WrongRecoveryCodesAreRepeatedAtSignIn()
    {
        using Browser browser = _site.OpenBrowser();
        (_, string[] recoveryCodes) = await TurnOnTwoFactorAsync(browser);
        using Browser other = _site.OpenBrowser();
        await other.SignInAsync(Email);

        for (int i = 0; i < 4; i++)
        {
            await other.PressAsync("Sign in", ("Code", "WRONG-CODE"));
            Assert.Contains("That code did not work", other.Text);
        }

        await other.PressAsync("Sign in", ("Code", "WRONG-CODE"));
        Assert.Contains("Too many attempts", other.Text);
        Assert.True(await _site.WithUsersAsync(async users =>
            await users.IsLockedOutAsync((await users.FindByEmailAsync(Email))!)));

        EmailMessage message = await _site.Mailbox.NextAsync();
        Assert.Equal(Email, message.To);
        Assert.Contains("is paused", message.Subject);
        Assert.True(_site.Mailbox.IsEmpty);

        await other.PressAsync("Sign in", ("Code", recoveryCodes[0]));
        Assert.Contains("Too many attempts", other.Text);
    }

    [Fact]
    public async Task Should_NeedACode_When_TurningTwoFactorOffOrReplacingRecoveryCodes()
    {
        using Browser browser = _site.OpenBrowser();
        (string key, string[] oldCodes) = await TurnOnTwoFactorAsync(browser);

        await browser.OpenAsync("/Account/Manage");
        await browser.PressAsync("Turn off", ("Code", Totp.WrongCodeFor(key)));
        Assert.Contains("nothing was changed", browser.Text);
        Assert.True((await _site.FindAsync(Email))!.TwoFactorEnabled);

        await browser.PressAsync("Get new recovery codes", ("Code", Totp.CodeFor(key)));
        string[] newCodes = ReadRecoveryCodes(browser);
        Assert.Equal(10, newCodes.Length);
        Assert.Empty(newCodes.Intersect(oldCodes));

        await browser.PressAsync("Turn off", ("Code", oldCodes[0]));
        Assert.Contains("nothing was changed", browser.Text);
        await browser.PressAsync("Turn off", ("Code", newCodes[0]));
        Assert.Contains("Two-factor sign-in is off", browser.Text);
        Assert.False((await _site.FindAsync(Email))!.TwoFactorEnabled);
    }

    [Fact]
    public async Task Should_LockTheAccount_When_WrongCodesAreRepeated()
    {
        using Browser browser = _site.OpenBrowser();
        (string key, _) = await TurnOnTwoFactorAsync(browser);
        await browser.OpenAsync("/Account/Manage");
        for (int i = 0; i < 5; i++)
            await browser.PressAsync("Turn off", ("Code", Totp.WrongCodeFor(key)));

        await browser.PressAsync("Turn off", ("Code", Totp.CodeFor(key)));

        Assert.Contains("Too many attempts", browser.Text);
        Assert.True((await _site.FindAsync(Email))!.TwoFactorEnabled);
    }

    [Fact]
    public async Task Should_StayOff_When_FirstCodeIsWrong()
    {
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        await browser.OpenAsync("/Account/Manage/EnableAuthenticator");
        string key = browser.Page.QuerySelector("p.form-text code")!.TextContent;

        await browser.PressAsync("Turn on", ("Code", Totp.WrongCodeFor(key)));

        Assert.Contains("That code did not work", browser.Text);
        Assert.Equal(key, browser.Page.QuerySelector("p.form-text code")!.TextContent);
        Assert.False((await _site.FindAsync(Email))!.TwoFactorEnabled);
    }

    [Theory]
    [InlineData("/Account/Manage")]
    [InlineData("/Account/Manage/EnableAuthenticator")]
    [InlineData("/Account/TwoFactor")]
    public async Task Should_GoToSignIn_When_NotSignedIn(string path)
    {
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync(path);
        Assert.StartsWith("/Account/Login", browser.Location);
    }

    [Fact]
    public async Task Should_KeepTheOnlyWayIn_When_AccountHasNoPassword()
    {
        await CreateBobAsync();
        using Browser browser = _site.OpenBrowser();

        await SignInExternallyAsync(browser);

        Assert.Equal("/Account/Manage", browser.Location);
        Assert.Contains("bob@example.com", browser.Text);
        Assert.DoesNotContain("Remove", browser.Text);
    }

    [Fact]
    public async Task Should_NotTakeOverAnAccount_When_OnlyTheAddressMatches()
    {
        _site.ExternalUser = ExternalUser("mallory-id", Email, isVerified: true);
        using Browser browser = _site.OpenBrowser();

        await SignInExternallyAsync(browser);

        Assert.Contains("No account is linked", browser.Text);
        await browser.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Login", browser.Location);
        Assert.Empty(await LoginsAsync());
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task Should_NotCreateAnAccount_When_NoneIsLinked(string allowRegistration)
    {
        using var site = new AccountSite(("Accounts:AllowRegistration", allowRegistration));
        site.ExternalUser = ExternalUser("bob-id", "bob@example.com", isVerified: true);
        using Browser browser = site.OpenBrowser();

        await SignInExternallyAsync(browser);

        Assert.Contains("No account is linked", browser.Text);
        Assert.Equal(allowRegistration == "true", browser.Text.Contains("Create an account"));
        Assert.Null(await site.FindAsync("bob@example.com"));
    }

    [Fact]
    public async Task Should_LinkSignInWithAndRemoveAProvider()
    {
        _site.ExternalUser = ExternalUser("alice-at-contoso", "other@example.com", isVerified: false);
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);

        await browser.PressAsync("Link Contoso");
        Assert.Contains("You can now sign in with Contoso", browser.Text);

        using Browser external = _site.OpenBrowser();
        await SignInExternallyAsync(external);
        Assert.Contains(Email, external.Text);

        await browser.PressAsync("Remove");
        Assert.Contains("The sign-in was removed", browser.Text);
        Assert.Empty(await LoginsAsync());
    }

    [Fact]
    public async Task Should_KeepTheOnlySignIn_When_RemovalIsPostedAnyway()
    {
        await CreateBobAsync();
        using Browser browser = _site.OpenBrowser();
        await SignInExternallyAsync(browser);

        await browser.PostAsync("/Account/Manage?handler=RemoveLogin", ("provider", AccountSite.Provider), ("key", "bob-id"));

        Assert.Contains("This is the only way you can sign in", browser.Text);
    }

    [Fact]
    public async Task Should_RefuseExternalSignIn_When_AccountIsLocked()
    {
        await CreateBobAsync();
        await _site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync("bob@example.com"))!, DateTimeOffset.MaxValue));

        using Browser browser = _site.OpenBrowser();
        await SignInExternallyAsync(browser);

        Assert.Contains("This account cannot sign in at the moment", browser.Text);
    }

    [Fact]
    public async Task Should_NotMoveALink_When_ItBelongsToSomeoneElse()
    {
        await CreateBobAsync();
        using Browser alice = _site.OpenBrowser();
        await alice.SignInAsync(Email);
        await alice.PressAsync("Link Contoso");

        Assert.Contains("already linked", alice.Text);
        Assert.Empty(await LoginsAsync());
    }

    [Fact]
    public async Task Should_StillAskForACode_When_SigningInThroughAProvider()
    {
        _site.ExternalUser = ExternalUser("alice-at-contoso", Email, isVerified: true);
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        await browser.PressAsync("Link Contoso");
        (string key, _) = await TurnOnTwoFactorAsync(browser, isSignedIn: true);

        using Browser external = _site.OpenBrowser();
        await SignInExternallyAsync(external);
        Assert.StartsWith("/Account/TwoFactor", external.Location);
        await external.PressAsync("Sign in", ("Code", Totp.CodeFor(key)));
        Assert.Contains(Email, external.Text);
    }

    [Fact]
    public async Task Should_ExplainAndChangeNothing_When_UserCancelsAtTheProvider()
    {
        _site.ExternalUser = null;
        using Browser browser = _site.OpenBrowser();

        await SignInExternallyAsync(browser);
        Assert.Contains("did not sign you in", browser.Text);

        await browser.SignInAsync(Email);
        await browser.PressAsync("Link Contoso");
        Assert.Contains("nothing was linked", browser.Text);
    }

    [Fact]
    public async Task Should_MarkCodeInputInvalidWithErrorDescription_When_TwoFactorSignInCodeIsWrongOrLockedOut()
    {
        using Browser browser = _site.OpenBrowser();
        (string key, string[] recoveryCodes) = await TurnOnTwoFactorAsync(browser);

        using Browser other = _site.OpenBrowser();
        await other.SignInAsync(Email);
        Assert.StartsWith("/Account/TwoFactor", other.Location);
        Assert.Null(other.Page.QuerySelector("#Code")!.GetAttribute("aria-invalid"));

        await other.PressAsync("Sign in", ("Code", Totp.WrongCodeFor(key)));
        AssertInvalidCodeInput(other, "That code did not work");

        await _site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(Email))!, DateTimeOffset.MaxValue));

        await other.PressAsync("Sign in", ("Code", recoveryCodes[0]));
        AssertInvalidCodeInput(other, "Too many attempts");
    }

    [Fact]
    public async Task Should_MarkCodeInputInvalidWithErrorDescription_When_ManageTwoFactorCodeIsWrongOrLockedOut()
    {
        using Browser browser = _site.OpenBrowser();
        (string key, _) = await TurnOnTwoFactorAsync(browser);

        await browser.OpenAsync("/Account/Manage");
        AngleSharp.Dom.IElement validInput = browser.Page.QuerySelector("#Code")!;
        Assert.Null(validInput.GetAttribute("aria-invalid"));
        Assert.Null(validInput.GetAttribute("aria-describedby"));

        await browser.PressAsync("Get new recovery codes", ("Code", Totp.WrongCodeFor(key)));
        AssertInvalidCodeInput(browser, "That code did not work, so nothing was changed.");

        await browser.PressAsync("Turn off", ("Code", Totp.WrongCodeFor(key)));
        AssertInvalidCodeInput(browser, "That code did not work, so nothing was changed.");

        await _site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(Email))!, DateTimeOffset.MaxValue));

        await browser.PressAsync("Get new recovery codes", ("Code", Totp.CodeFor(key)));
        AssertInvalidCodeInput(browser, "Too many attempts");

        await browser.PressAsync("Turn off", ("Code", Totp.CodeFor(key)));
        AssertInvalidCodeInput(browser, "Too many attempts");
    }

    private static void AssertInvalidCodeInput(Browser browser, string expectedError)
    {
        AngleSharp.Dom.IElement input = browser.Page.QuerySelector("#Code")!;
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        string? describedBy = input.GetAttribute("aria-describedby");
        Assert.Equal("code-error", describedBy);
        Assert.Contains(expectedError, browser.Page.QuerySelector($"#{describedBy}")!.TextContent);
    }

    /// <summary>Adds Bob, who has no password and can only sign in through the provider.</summary>
    private async Task CreateBobAsync()
    {
        const string bob = "bob@example.com";
        await _site.WithUsersAsync(async users =>
        {
            var user = new ApplicationUser { UserName = bob, Email = bob, EmailConfirmed = true };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            return await users.AddLoginAsync(user, new UserLoginInfo(AccountSite.Provider, "bob-id", "Contoso"));
        });
        _site.ExternalUser = ExternalUser("bob-id", bob, isVerified: true);
    }

    private static Claim[] ExternalUser(string id, string email, bool isVerified) =>
    [
        new("sub", id),
        new("email", email),
        new("email_verified", isVerified ? "true" : "false")
    ];

    private static async Task SignInExternallyAsync(Browser browser)
    {
        await browser.OpenAsync("/Account/Login?returnUrl=%2FAccount%2FManage");
        await browser.PressAsync("Continue with Contoso");
    }

    private Task<IList<UserLoginInfo>> LoginsAsync() => _site.WithUsersAsync(async users =>
        await users.GetLoginsAsync((await users.FindByEmailAsync(Email))!));

    private static async Task<(string Key, string[] RecoveryCodes)> TurnOnTwoFactorAsync(Browser browser, bool isSignedIn = false)
    {
        if (!isSignedIn)
            await browser.SignInAsync(Email);
        await browser.OpenAsync("/Account/Manage/EnableAuthenticator");
        string key = browser.Page.QuerySelector("p.form-text code")!.TextContent;
        await browser.PressAsync("Turn on", ("Code", Totp.CodeFor(key)));
        return (key, ReadRecoveryCodes(browser));
    }

    private static string[] ReadRecoveryCodes(Browser browser) =>
        browser.Page.QuerySelectorAll(".recovery-codes code").Select(code => code.TextContent).ToArray();
}
