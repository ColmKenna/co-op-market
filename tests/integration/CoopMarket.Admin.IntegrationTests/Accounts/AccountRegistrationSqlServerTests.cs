using CoopMarket.Accounts;
using CoopMarket.Admin.IntegrationTests.Infrastructure;
using CoopMarket.Data;
using CoopMarket.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CoopMarket.Admin.IntegrationTests.Accounts;

/// <summary>Covers transactions and concurrent requests, which need the real database.</summary>
[Collection(Task02SqlServerCollection.Name)]
public sealed class AccountRegistrationSqlServerTests(Task02SqlServerFactory sqlServer)
{
    private readonly string _email = $"{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task Should_CreateOneAccountWithItsConsents_When_RequestsRace()
    {
        IdentityResult[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RegisterAsync("Alice")));

        Assert.Single(results, result => result.Succeeded);
        Assert.All(results.Where(result => !result.Succeeded), result =>
            Assert.All(result.Errors, error => Assert.StartsWith("Duplicate", error.Code)));
        await sqlServer.RunInScopeAsync(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            ApplicationUser user = Assert.Single(await db.Users.Where(user => user.Email == _email).ToListAsync());
            Assert.Equal(2, await db.ConsentRecords.CountAsync(consent => consent.UserId == user.Id));
            Assert.Equal(2, await db.UserClaims.CountAsync(claim => claim.UserId == user.Id));
        });
    }

    [Fact]
    public async Task Should_CountEveryAttempt_When_TheyArriveTogether()
    {
        await RegisterAsync("Alice");

        // Exactly the limit, so one lost attempt would leave the account open.
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => sqlServer.RunInScopeAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await users.FindByEmailAsync(_email))!;
            Assert.True((await users.AccessFailedAsync(user)).Succeeded);
        })));

        await sqlServer.RunInScopeAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True(await users.IsLockedOutAsync((await users.FindByEmailAsync(_email))!));
        });
    }

    [Fact]
    public async Task Should_PauseAndEmailOnce_When_TwentyWrongPasswordsArriveTogether()
    {
        var mailbox = new Mailbox();
        await using WebApplicationFactory<Program> site = sqlServer.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Host", "smtp.example.com");
            builder.UseSetting("Email:FromAddress", "accounts@example.com");
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailTransport>(mailbox));
        });
        await RegisterAsync("Alice");
        await sqlServer.RunInScopeAsync(services => services.GetRequiredService<ApplicationDbContext>().Users
            .Where(user => user.Email == _email)
            .ExecuteUpdateAsync(update => update.SetProperty(user => user.EmailConfirmed, true)));
        var options = new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false };
        Browser[] browsers = Enumerable.Range(0, 20).Select(_ => new Browser(site.CreateClient(options))).ToArray();

        await Task.WhenAll(browsers.Select(browser => browser.SignInAsync(_email, "Wrong123!")));
        await browsers[0].SignInAsync(_email, "Password123!");

        Assert.All(browsers, browser => Assert.Contains("Wrong email or password", browser.Text));
        EmailMessage message = await mailbox.NextAsync();
        Assert.Equal(_email, message.To);
        Assert.Contains("is paused", message.Subject);
        Assert.True(mailbox.IsEmpty);
        foreach (Browser browser in browsers)
            browser.Dispose();
    }

    [Fact]
    public async Task Should_LeaveNoAccount_When_ConsentCannotBeSaved()
    {
        await sqlServer.RunInScopeAsync(services => services.GetRequiredService<ApplicationDbContext>().Database
            .ExecuteSqlRawAsync("ALTER TABLE ConsentRecords WITH NOCHECK ADD CONSTRAINT CK_Refuse CHECK (Kind = '') "));
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => RegisterAsync("Alice"));
        }
        finally
        {
            await sqlServer.RunInScopeAsync(services => services.GetRequiredService<ApplicationDbContext>().Database
                .ExecuteSqlRawAsync("ALTER TABLE ConsentRecords DROP CONSTRAINT CK_Refuse"));
        }

        await sqlServer.RunInScopeAsync(async services => Assert.False(
            await services.GetRequiredService<ApplicationDbContext>().Users.AnyAsync(user => user.Email == _email)));
    }

    private async Task<IdentityResult> RegisterAsync(string displayName)
    {
        IdentityResult result = null!;
        await sqlServer.RunInScopeAsync(async services => result = await services
            .GetRequiredService<AccountRegistration>()
            .CreateAsync(
                new ApplicationUser { UserName = _email, Email = _email, FullName = "Alice Byrne" },
                displayName,
                "Password123!",
                CancellationToken.None));
        return result;
    }
}
