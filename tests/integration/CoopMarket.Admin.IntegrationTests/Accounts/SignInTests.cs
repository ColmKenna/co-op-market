using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

public sealed class SignInTests : IDisposable
{
    private const string Email = "alice@example.com";
    private const string Wrong = "Wrong123!";
    private const string Refused = "Wrong email or password. After 5 wrong attempts, sign-in is paused for 15 minutes.";

    // Starts at the real time, because the test client's cookies follow the real clock.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly AccountSite _site;

    public SignInTests() => _site = new AccountSite { Clock = _clock };

    public void Dispose() => _site.Dispose();

    [Fact]
    public async Task Should_AnswerInTheSameWay_When_SignInFails()
    {
        await _site.CreateUserAsync(Email);
        await _site.CreateUserAsync("paused@example.com");
        await _site.CreateUserAsync("suspended@example.com");
        await _site.CreateUserAsync("unconfirmed@example.com", isConfirmed: false);
        await LockUntilAsync("paused@example.com", _clock.GetUtcNow().AddMinutes(15));
        await LockUntilAsync("suspended@example.com", DateTimeOffset.MaxValue);
        using Browser browser = _site.OpenBrowser();
        var answers = new HashSet<string>();

        foreach ((string email, string password) in new[]
                 {
                     ("unknown@example.com", AccountSite.Password),
                     (Email, Wrong),
                     ("paused@example.com", AccountSite.Password),
                     ("suspended@example.com", AccountSite.Password),
                     ("unconfirmed@example.com", Wrong)
                 })
        {
            await browser.SignInAsync(email, password);
            answers.Add(browser.Text);
        }

        Assert.Contains(Refused, Assert.Single(answers));
    }

    [Fact]
    public async Task Should_PauseAndEmailOnce_When_FiveAttemptsFail()
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();

        await FailAsync(browser, times: 4);
        Assert.Null((await _site.FindAsync(Email))!.LockoutEnd);
        await FailAsync(browser, times: 3);

        EmailMessage message = await _site.Mailbox.NextAsync();
        Assert.Equal(Email, message.To);
        Assert.Contains("is paused", message.Subject);
        Assert.Contains("https://localhost/Account/ForgotPassword", message.Body);
        Assert.True(_site.Mailbox.IsEmpty);

        _clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        await browser.SignInAsync(Email);
        Assert.Contains(Refused, browser.Text);

        _clock.Advance(TimeSpan.FromSeconds(2));
        await browser.SignInAsync(Email);
        Assert.Equal("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_StartCountingAgain_When_SignInSucceeds()
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();

        await FailAsync(browser, times: 4);
        await browser.SignInAsync(Email);
        await FailAsync(browser, times: 4);
        await browser.SignInAsync(Email);

        Assert.Equal("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_OfferANewLinkOnlyForTheRightPassword_When_AddressIsNotConfirmed()
    {
        await _site.CreateUserAsync(Email, isConfirmed: false);
        using Browser browser = _site.OpenBrowser();

        await browser.SignInAsync(Email);
        Assert.Contains("Confirm your email address first", browser.Text);
        await browser.PressAsync("Send it again");
        Assert.Contains("Confirm", (await _site.Mailbox.NextAsync()).Subject);

        await FailAsync(browser, times: 5);
        await browser.SignInAsync(Email);
        Assert.Contains(Refused, browser.Text); // paused, like any other account
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task Should_KeepTheCookieOnlyForMembersWhoAskForIt(bool rememberMe, bool isAdministrator, bool isKept)
    {
        await _site.CreateUserAsync(Email);
        if (isAdministrator)
            await MakeAdministratorAsync();

        DateTimeOffset? expiry = await _site.CookieExpiryAfterSignInAsync(Email, rememberMe);

        Assert.Equal(isKept, expiry is not null);
        if (isKept)
            Assert.Equal(_clock.GetUtcNow().AddDays(30), expiry!.Value, TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData(29, true)]
    [InlineData(31, false)]
    public async Task Should_CountThirtyDaysFromTheLastVisit(int idleDays, bool isSignedIn)
    {
        await _site.CreateUserAsync(Email);
        using Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);

        // The framework's own rule would not renew this early, and would end the session too soon.
        _clock.Advance(TimeSpan.FromDays(10));
        await browser.OpenAsync("/Account/Manage");
        _clock.Advance(TimeSpan.FromDays(idleDays));
        await browser.OpenAsync("/Account/Manage");

        Assert.Equal(isSignedIn, browser.Location == "/Account/Manage");
    }

    [Fact]
    public async Task Should_AcceptAUserName_When_ItIsNotAnEmailAddress()
    {
        await _site.WithUsersAsync(users => users.CreateAsync(
            new ApplicationUser { UserName = "staff", Email = Email, EmailConfirmed = true }, AccountSite.Password));
        using Browser browser = _site.OpenBrowser();

        await browser.SignInAsync("staff");
        Assert.Equal("/Account/Manage", browser.Location);
        await browser.SignInAsync(Email);
        Assert.Equal("/Account/Manage", browser.Location);
    }

    private static async Task FailAsync(Browser browser, int times)
    {
        for (int i = 0; i < times; i++)
        {
            await browser.SignInAsync(Email, Wrong);
            Assert.Contains(Refused, browser.Text);
        }
    }

    private Task LockUntilAsync(string email, DateTimeOffset end) => _site.WithUsersAsync(async users =>
        await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(email))!, end));

    private async Task MakeAdministratorAsync()
    {
        await _site.WithServiceAsync<RoleManager<IdentityRole>, bool>(async roles =>
            await roles.RoleExistsAsync(ProtectedAdminRoles.SysAdmin) ||
            (await roles.CreateAsync(new IdentityRole(ProtectedAdminRoles.SysAdmin))).Succeeded);
        IdentityResult result = await _site.WithUsersAsync(async users =>
            await users.AddToRoleAsync((await users.FindByEmailAsync(Email))!, ProtectedAdminRoles.SysAdmin));
        Assert.True(result.Succeeded);
    }
}
