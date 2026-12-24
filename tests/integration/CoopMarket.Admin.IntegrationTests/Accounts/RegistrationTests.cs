using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using CoopMarket.Accounts;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using Duende.IdentityServer.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

public sealed class RegistrationTests : IDisposable
{
    private const string Email = "new@example.com";
    private const string ClientId = "website";
    private const string ClientSignIn = "https://shop.example/Account/Login";
    private const string Adult = "I am 18";
    private const string Privacy = "I agree to the privacy notice";

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly AccountSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public async Task Should_AskForEverythingWithNothingTicked_When_FormOpens()
    {
        using Browser browser = _site.OpenBrowser();

        await browser.OpenAsync("/Account/Register");

        foreach (string label in new[] { "Full name", "Name others will see", "Email", "Password", "Confirm password", Adult, Privacy })
            Assert.Contains(browser.Page.QuerySelectorAll("label"), element => element.TextContent.Trim().StartsWith(label));
        Assert.All(browser.Page.QuerySelectorAll<IHtmlInputElement>("input[type=checkbox]"), box => Assert.False(box.IsChecked));
        Assert.Contains("What we keep", browser.Page.QuerySelector("details.privacy-notice")!.TextContent);
    }

    [Fact]
    public async Task Should_ExposeAriaRequiredOnMandatoryCheckboxes_When_FormOpens()
    {
        using Browser browser = _site.OpenBrowser();

        await browser.OpenAsync("/Account/Register");

        Assert.NotNull(browser.Page.QuerySelector("form[novalidate]"));
        Assert.NotNull(browser.Page.QuerySelector(".required-fields-legend"));

        IHtmlInputElement? isAdult = browser.Page.QuerySelector<IHtmlInputElement>("input[type='checkbox'][name='Input.IsAdult']");
        IHtmlInputElement? acceptsPrivacy = browser.Page.QuerySelector<IHtmlInputElement>("input[type='checkbox'][name='Input.AcceptsPrivacyNotice']");

        Assert.NotNull(isAdult);
        Assert.NotNull(acceptsPrivacy);
        Assert.Equal("true", isAdult.GetAttribute("aria-required"));
        Assert.Equal("true", acceptsPrivacy.GetAttribute("aria-required"));
        Assert.False(isAdult.HasAttribute("required"));
        Assert.False(acceptsPrivacy.HasAttribute("required"));
        Assert.Equal("adult-error", isAdult.GetAttribute("aria-describedby"));
        Assert.Equal("privacy-error", acceptsPrivacy.GetAttribute("aria-describedby"));

        IHtmlCollection<IElement> requiredMarkers = browser.Page.QuerySelectorAll("span.required");
        Assert.NotEmpty(requiredMarkers);
        Assert.All(requiredMarkers, marker => Assert.Equal("true", marker.GetAttribute("aria-hidden")));
    }

    [Theory]
    [InlineData("FullName", " ", "Enter your full name")]
    [InlineData("DisplayName", "", "Enter the name that others will see")]
    [InlineData("Email", "", "Email field is required")]
    [InlineData("Email", "nobody", "Enter a valid email address")]
    [InlineData("ConfirmPassword", "Password123?", "The passwords do not match")]
    [InlineData("IsAdult", null, "You must be 18 or older")]
    [InlineData("AcceptsPrivacyNotice", null, "Agree to the privacy notice")]
    public async Task Should_CreateNothing_When_SomethingIsMissing(string field, string? value, string message)
    {
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/Register");
        if (field != "IsAdult") browser.Tick(Adult);
        if (field != "AcceptsPrivacyNotice") browser.Tick(Privacy);

        await browser.PressAsync("Create account", Fields(Email)
            .Select(input => input.Name == "Input." + field ? (input.Name, value!) : input).ToArray());

        Assert.Contains(message, browser.Text);
        Assert.Null(await _site.FindAsync(Email));
        Assert.True(_site.Mailbox.IsEmpty);
    }

    [Theory]
    [InlineData("passw1!", false)] // 7 characters
    [InlineData("passwo1!", true)] // 8 characters, with no upper-case letter
    [InlineData("password!", false)]
    [InlineData("password1", false)]
    public async Task Should_FollowThePasswordRule(string password, bool accepted)
    {
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, Email, password);

        Assert.Equal(accepted, browser.Text.Contains("Check your email"));
        Assert.Equal(accepted, await _site.FindAsync(Email) is not null);
    }

    [Fact]
    public async Task Should_KeepEverythingExceptThePasswords_When_FormIsRefused()
    {
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, Email, "weak");

        string? Value(string name) => browser.Page.QuerySelector<IHtmlInputElement>($"input[name='Input.{name}']")!.Value;
        Assert.Equal("Alice Byrne", Value("FullName"));
        Assert.Equal("Alice B", Value("DisplayName"));
        Assert.Equal(Email, Value("Email"));
        Assert.Equal("", Value("Password"));
        Assert.Equal("", Value("ConfirmPassword"));
        Assert.All(browser.Page.QuerySelectorAll<IHtmlInputElement>("input[type=checkbox]"), box => Assert.True(box.IsChecked));
    }

    [Fact]
    public async Task Should_SaveNamesAndConsents_When_AccountIsCreated()
    {
        using var site = new AccountSite { Clock = new FakeTimeProvider(Now) };
        using Browser browser = site.OpenBrowser();

        await RegisterAsync(browser, Email);

        ApplicationUser user = (await site.FindAsync(Email))!;
        Assert.False(user.EmailConfirmed);
        Assert.Equal("Alice Byrne", user.FullName);
        IList<System.Security.Claims.Claim> claims = await site.WithUsersAsync(users => users.GetClaimsAsync(user));
        Assert.Equal(["name=Alice Byrne", "nickname=Alice B"], claims.Select(claim => $"{claim.Type}={claim.Value}").Order());

        List<ConsentRecord> consents = await site.WithServiceAsync<ApplicationDbContext, List<ConsentRecord>>(
            db => db.ConsentRecords.Where(consent => consent.UserId == user.Id).ToListAsync());
        Assert.Equal(
            [(ConsentKind.AgeOver18, null), (ConsentKind.PrivacyNotice, PrivacyNotice.Version)],
            consents.Select(consent => (consent.Kind, consent.NoticeVersion)).OrderByDescending(consent => consent.Kind));
        Assert.All(consents, consent => Assert.Equal(Now, consent.GivenAtUtc));
    }

    [Fact]
    public async Task Should_AnswerInTheSameWay_When_AddressAlreadyHasAnAccount()
    {
        string existing = await _site.CreateUserAsync("taken@example.com");
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, "free@example.com");
        string answerForNew = WithoutVariableParts(browser, "free@example.com");
        await RegisterAsync(browser, "TAKEN@example.com");

        Assert.Equal(answerForNew, WithoutVariableParts(browser, "TAKEN@example.com"));
        Assert.StartsWith("Confirm", (await _site.Mailbox.NextAsync()).Subject);
        EmailMessage toOwner = await _site.Mailbox.NextAsync();
        Assert.StartsWith("You already have", toOwner.Subject);
        Assert.DoesNotContain("code=", toOwner.Body);
        Assert.Contains("/Account/ForgotPassword", toOwner.Body);
        ApplicationUser owner = (await _site.FindAsync("taken@example.com"))!;
        Assert.Equal(existing, owner.Id);
        Assert.Null(owner.FullName);
        Assert.Equal(0, await _site.WithServiceAsync<ApplicationDbContext, int>(
            db => db.ConsentRecords.CountAsync(consent => consent.UserId == existing)));
    }

    [Theory]
    [InlineData("free@example.com")]
    [InlineData("taken@example.com")]
    public async Task Should_ExplainWeakPasswordWithoutRevealingTheAccount(string email)
    {
        await _site.CreateUserAsync("taken@example.com");
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, email, "password");

        Assert.Contains("Passwords must have at least one digit", browser.Text);
        Assert.True(_site.Mailbox.IsEmpty);
    }

    [Fact]
    public async Task Should_ConfirmOnlyWhenTheButtonIsPressed()
    {
        using Browser browser = _site.OpenBrowser();
        await RegisterAsync(browser, Email);
        await browser.SignInAsync(Email);
        Assert.Contains("Confirm your email address first", browser.Text);

        string link = await _site.Mailbox.NextLinkAsync(Email);
        await browser.OpenAsync(link);
        Assert.False((await _site.FindAsync(Email))!.EmailConfirmed); // a mail scanner opening the link changes nothing
        await browser.PressAsync("Confirm email address");
        Assert.Contains("Email address confirmed", browser.Text);

        await browser.OpenAsync(link);
        Assert.Contains("Already confirmed", browser.Text);

        await browser.OpenAsync(browser.Page.QuerySelector("a.btn-primary")!.GetAttribute("href")!);
        await browser.PressAsync("Sign in", ("Input.Username", Email), ("Input.Password", AccountSite.Password));
        Assert.Equal("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_SayAlreadyConfirmed_When_ButtonIsPressedAgain()
    {
        using Browser first = _site.OpenBrowser();
        using Browser second = _site.OpenBrowser();
        await RegisterAsync(first, Email);
        string link = await _site.Mailbox.NextLinkAsync(Email);
        await first.OpenAsync(link);
        await second.OpenAsync(link);

        await first.PressAsync("Confirm email address");
        await second.PressAsync("Confirm email address");

        Assert.Contains("Already confirmed", second.Text);
        Assert.NotNull(second.Page.QuerySelector("a.btn-primary"));
    }

    [Theory]
    [InlineData(23 * 60 + 59, true)]
    [InlineData(24 * 60 + 1, false)]
    public async Task Should_AcceptTheLinkForOneDay(int ageInMinutes, bool accepted)
    {
        using Browser browser = _site.OpenBrowser();
        await RegisterAsync(browser, Email);
        string link = await _site.Mailbox.NextLinkAsync(Email);

        await browser.OpenAsync(await _site.AgeLinkAsync(
            link, EmailConfirmationTokenProvider.ProviderName, TimeSpan.FromMinutes(ageInMinutes)));
        await browser.PressAsync("Confirm email address");

        Assert.Contains(accepted ? "Email address confirmed" : "This link has expired or been replaced", browser.Text);
        Assert.Equal(accepted, (await _site.FindAsync(Email))!.EmailConfirmed);
    }

    [Fact]
    public async Task Should_StopEveryEarlierLink_When_NewOneIsSent()
    {
        using Browser browser = _site.OpenBrowser();
        await RegisterAsync(browser, Email);
        var links = new List<string> { await _site.Mailbox.NextLinkAsync(Email) };
        _site.EndEmailCooldown();
        await browser.PressAsync("Send it again");
        links.Add(await _site.Mailbox.NextLinkAsync(Email));
        _site.EndEmailCooldown();
        await ResendAsync(browser, Email);
        links.Add(await _site.Mailbox.NextLinkAsync(Email));

        foreach (string old in links[..2])
        {
            await browser.OpenAsync(old);
            await browser.PressAsync("Confirm email address");
            Assert.Contains("This link has expired or been replaced", browser.Text);
        }

        await browser.SignInAsync(Email);
        Assert.Contains("Confirm your email address first", browser.Text);
        await browser.OpenAsync(links[2]);
        await browser.PressAsync("Confirm email address");
        Assert.Contains("Email address confirmed", browser.Text);
    }

    [Fact]
    public async Task Should_KeepTheFirstLinkWorking_When_AskedAgainWithinAMinute()
    {
        using Browser browser = _site.OpenBrowser();
        await RegisterAsync(browser, Email);
        string link = await _site.Mailbox.NextLinkAsync(Email);

        await browser.PressAsync("Send it again");

        Assert.Contains("Check your email", browser.Text);
        Assert.True(_site.Mailbox.IsEmpty);
        await browser.OpenAsync(link);
        await browser.PressAsync("Confirm email address");
        Assert.Contains("Email address confirmed", browser.Text);
    }

    [Fact]
    public async Task Should_AnswerInTheSameWay_When_NewLinkIsAskedForAnyAddress()
    {
        await _site.CreateUserAsync("confirmed@example.com");
        await _site.CreateUserAsync("waiting@example.com", isConfirmed: false);
        using Browser browser = _site.OpenBrowser();
        var answers = new HashSet<string>();

        foreach (string email in new[] { "unknown@example.com", "confirmed@example.com", "waiting@example.com" })
        {
            await ResendAsync(browser, email);
            answers.Add(browser.Text.Replace(email, ""));
        }

        Assert.Single(answers);
        EmailMessage toConfirmed = await _site.Mailbox.NextAsync();
        Assert.Equal("confirmed@example.com", toConfirmed.To);
        Assert.DoesNotContain("code=", toConfirmed.Body);
        Assert.Contains("code=", (await _site.Mailbox.NextAsync()).Body);
        Assert.True(_site.Mailbox.IsEmpty);
    }

    [Theory]
    [InlineData("userId=missing&code=abc")]
    [InlineData("code=!!!")]
    [InlineData("")]
    public async Task Should_OfferANewLink_When_ConfirmationLinkIsWrong(string query)
    {
        await _site.CreateUserAsync(Email, isConfirmed: false);
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/ConfirmEmail?" + query);
        await browser.PressAsync("Confirm email address");
        Assert.Contains("This link has expired or been replaced", browser.Text);

        await browser.PressAsync("Send a new link", ("Email", Email));

        Assert.Contains("Check your email", browser.Text);
        Assert.Contains("code=", (await _site.Mailbox.NextAsync()).Body);
    }

    [Fact]
    public async Task Should_LeadBackToTheApplication_When_VisitorCameFromOne()
    {
        await AddWebsiteAsync();
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/connect/authorize?client_id=website&response_type=code&scope=openid" +
                                "&redirect_uri=https://shop.example/signin-oidc&prompt=create");
        Assert.StartsWith("/Account/Register", browser.Location);
        await FillInAndCreateAsync(browser, Email);

        // Confirmed in another browser, as when the email is read on a phone.
        using Browser phone = _site.OpenBrowser();
        await phone.OpenAsync(await _site.Mailbox.NextLinkAsync(Email));
        await phone.PressAsync("Confirm email address");

        IHtmlAnchorElement signIn = phone.Page.QuerySelector<IHtmlAnchorElement>("a.btn-primary")!;
        Assert.Equal("Sign in to Corner Shop", signIn.TextContent.Trim());
        Assert.Equal(ClientSignIn, signIn.Href);
    }

    [Theory]
    [InlineData("/listings/1?place=Cork&radius=50", "/listings/1?place=Cork&radius=50")]
    [InlineData("https://evil.example/", null)]
    [InlineData("//evil.example/", null)]
    [InlineData("/\\evil.example/", null)]
    [InlineData("~/listings", null)]
    public async Task Should_LeadBackToThePageTheVisitorCameFrom(string returnPage, string? kept)
    {
        await AddWebsiteAsync();
        string expected = kept is null ? ClientSignIn : $"{ClientSignIn}?returnUrl={Uri.EscapeDataString(kept)}";
        string wayBack = "https://shop.example" + (kept ?? "/");
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/connect/authorize?client_id=website&response_type=code&scope=openid" +
                                "&redirect_uri=https://shop.example/signin-oidc&prompt=create" +
                                $"&return_page={Uri.EscapeDataString(returnPage)}");
        Assert.Equal(wayBack, LinkTo(browser, "Back to Corner Shop"));

        // A refused form keeps the way back too.
        await browser.PressAsync("Create account", Fields(Email));
        Assert.Equal(wayBack, LinkTo(browser, "Back to Corner Shop"));
        await FillInAndCreateAsync(browser, Email);
        string first = await _site.Mailbox.NextLinkAsync(Email);
        _site.EndEmailCooldown();
        await browser.PressAsync("Send it again");
        string second = await _site.Mailbox.NextLinkAsync(Email);

        // The first link was replaced by the second. Both are opened in another browser.
        using Browser phone = _site.OpenBrowser();
        await phone.OpenAsync(first);
        await phone.PressAsync("Confirm email address");
        Assert.Equal(kept ?? "", phone.Page.QuerySelector<IHtmlInputElement>("input[name=ReturnPage]")!.Value);
        await phone.OpenAsync(second);
        await phone.PressAsync("Confirm email address");
        Assert.Equal(expected, LinkTo(phone, "Sign in to Corner Shop"));
    }

    [Fact]
    public async Task Should_LeadBackFromSignIn_When_AVisitorChangesTheirMind()
    {
        await AddWebsiteAsync();
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/connect/authorize?client_id=website&response_type=code&scope=openid" +
                                "&redirect_uri=https://shop.example/signin-oidc&return_page=%2Flistings%2F1");
        Assert.StartsWith("/Account/Login", browser.Location);
        Assert.Equal("https://shop.example/listings/1", LinkTo(browser, "Back to Corner Shop"));

        await browser.OpenAsync("/Account/Login");
        Assert.DoesNotContain("Back to", browser.Text);
    }

    [Fact]
    public async Task Should_ReachSignIn_When_VisitorAlreadyHasAnAccount()
    {
        await AddWebsiteAsync();
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/connect/authorize?client_id=website&response_type=code&scope=openid" +
                                "&redirect_uri=https://shop.example/signin-oidc&prompt=create");
        string returnUrl = browser.Page.QuerySelectorAll<IHtmlAnchorElement>("a")
            .Single(link => link.TextContent == "Sign in instead").GetAttribute("href")!;

        await browser.OpenAsync(returnUrl);

        Assert.StartsWith("/Account/Login", browser.Location);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    public async Task Should_StayOnThisSite_When_LinkNamesAnUnknownApplication(string client)
    {
        await AddWebsiteAsync();
        using Browser browser = _site.OpenBrowser();
        await RegisterAsync(browser, Email);
        string link = await _site.Mailbox.NextLinkAsync(Email);

        await browser.OpenAsync($"{link}&client={Uri.EscapeDataString(client)}");
        await browser.PressAsync("Confirm email address");

        Assert.Equal("/Account/Login", browser.Page.QuerySelector("a.btn-primary")!.GetAttribute("href"));
    }

    [Theory]
    [InlineData("", "Email field is required")]
    [InlineData("not-an-email", "Enter a valid email address")]
    public async Task Should_MarkEmailInputInvalidWithErrorDescription_When_ResendConfirmationEmailIsInvalid(
        string email, string expectedError)
    {
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/ResendConfirmation");

        IElement validInput = browser.Page.QuerySelector("#Email")!;
        Assert.Null(validInput.GetAttribute("aria-invalid"));

        await browser.PressAsync("Send a new link", ("Email", email));

        IElement invalidInput = browser.Page.QuerySelector("#Email")!;
        Assert.Equal("true", invalidInput.GetAttribute("aria-invalid"));
        Assert.Equal("email-error", invalidInput.GetAttribute("aria-describedby"));
        Assert.Contains(expectedError, browser.Page.QuerySelector("#email-error")!.TextContent);
    }

    [Fact]
    public async Task Should_MarkEmailInputInvalidWithErrorDescription_When_ResendFromRejectedConfirmationLinkIsInvalid()
    {
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/ConfirmEmail?userId=missing&code=abc");
        await browser.PressAsync("Confirm email address");

        IElement validInput = browser.Page.QuerySelector("#Email")!;
        Assert.Null(validInput.GetAttribute("aria-invalid"));

        await browser.PressAsync("Send a new link", ("Email", "not-an-email"));

        IElement invalidInput = browser.Page.QuerySelector("#Email")!;
        Assert.Equal("true", invalidInput.GetAttribute("aria-invalid"));
        Assert.Equal("email-error", invalidInput.GetAttribute("aria-describedby"));
        Assert.Contains("Enter a valid email address", browser.Page.QuerySelector("#email-error")!.TextContent);
    }

    private static string LinkTo(Browser browser, string text) => browser.Page.QuerySelectorAll<IHtmlAnchorElement>("a")
        .Single(link => link.TextContent.Trim() == text).GetAttribute("href")!;

    private Task AddWebsiteAsync() => _site.AddClientAsync(
        new Client
        {
            ClientId = ClientId,
            ClientName = "Corner Shop",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = false,
            RequireClientSecret = false,
            RedirectUris = { "https://shop.example/signin-oidc" },
            InitiateLoginUri = ClientSignIn,
            AllowedScopes = { "openid" }
        },
        new Duende.IdentityServer.Models.IdentityResources.OpenId());

    private static async Task RegisterAsync(Browser browser, string email, string password = AccountSite.Password)
    {
        await browser.OpenAsync("/Account/Register");
        await FillInAndCreateAsync(browser, email, password);
    }

    private static async Task FillInAndCreateAsync(Browser browser, string email, string password = AccountSite.Password)
    {
        browser.Tick(Adult);
        browser.Tick(Privacy);
        await browser.PressAsync("Create account", Fields(email, password));
    }

    private static (string Name, string Value)[] Fields(string email, string password = AccountSite.Password) =>
    [
        ("Input.FullName", "Alice Byrne"),
        ("Input.DisplayName", "Alice B"),
        ("Input.Email", email),
        ("Input.Password", password),
        ("Input.ConfirmPassword", password)
    ];

    private static async Task ResendAsync(Browser browser, string email)
    {
        await browser.OpenAsync("/Account/ResendConfirmation");
        await browser.PressAsync("Send a new link", ("Email", email));
        Assert.Contains("Check your email", browser.Text);
    }

    /// <summary>The page's markup without the address and the antiforgery token.</summary>
    private static string WithoutVariableParts(Browser browser, string email) => Regex.Replace(
        browser.Page.Body!.InnerHtml.Replace(email, ""),
        "name=\"__RequestVerificationToken\"[^>]*", "");
}
