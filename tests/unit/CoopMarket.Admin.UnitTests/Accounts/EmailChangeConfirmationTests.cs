using System.Text;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Email;
using CoopMarket.Pages.Account;
using CoopMarket.Services.Users;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace CoopMarket.Admin.UnitTests.Accounts;

public sealed class EmailChangeConfirmationTests
{
    private const string TokenProviderName = "TestChangeEmailProvider";
    private const string UserId = "user-1";
    private const string OtherUserId = "user-2";
    private const string OldEmail = "member@example.com";
    private const string NewEmail = "new.member@example.com";
    private const string ValidToken = "valid-change-email-token";

    [Fact]
    public async Task Should_ReturnAlreadyConfirmed_When_UserEmailMatchesNewEmail()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, 250, TimeSpan.Zero));
        using TestHarness harness = await CreateHarnessAsync(fakeTime, OldEmail, OldEmail);

        ConfirmEmailChangeModel model = harness.CreateModel(UserId, OldEmail.ToUpperInvariant(), ValidToken);
        await model.OnGetAsync();
        Assert.Equal(ConfirmationStep.AlreadyConfirmed, model.Step);

        await model.OnPostAsync(CancellationToken.None);
        Assert.Equal(ConfirmationStep.AlreadyConfirmed, model.Step);
        harness.UserDetails.Verify(
            s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(null, NewEmail)]
    [InlineData("", NewEmail)]
    [InlineData("missing-user", NewEmail)]
    [InlineData(UserId, null)]
    [InlineData(UserId, "   ")]
    public async Task Should_ReturnLinkRejected_When_UserOrEmailIsMissing(string? userId, string? email)
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, 250, TimeSpan.Zero));
        using TestHarness harness = await CreateHarnessAsync(fakeTime, OldEmail, OldEmail);

        ConfirmEmailChangeModel model = harness.CreateModel(userId, email, ValidToken);
        await model.OnPostAsync(CancellationToken.None);

        Assert.Equal(ConfirmationStep.LinkRejected, model.Step);
        harness.UserDetails.Verify(
            s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(NewEmail, "other-custom-name")]
    [InlineData("other@example.com", NewEmail)]
    public async Task Should_ReturnLinkRejectedAndRollback_When_TargetEmailOrUserNameCollides(
        string otherEmail, string otherUserName)
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, 250, TimeSpan.Zero));
        using TestHarness harness = await CreateHarnessAsync(fakeTime, OldEmail, OldEmail);
        await harness.SeedUserAsync(OtherUserId, otherEmail, otherUserName);

        ConfirmEmailChangeModel model = harness.CreateModel(UserId, NewEmail, ValidToken);
        await model.OnPostAsync(CancellationToken.None);

        Assert.Equal(ConfirmationStep.LinkRejected, model.Step);
        ApplicationUser unchanged = (await harness.FindUserFromDatabaseAsync(UserId))!;
        Assert.Equal(OldEmail, unchanged.Email);
        Assert.Equal(OldEmail, unchanged.UserName);
        harness.UserDetails.Verify(
            s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(0, 1000)]
    [InlineData(350, 650)]
    [InlineData(999, 1)]
    public async Task Should_UpdateEmailAndUserNameRevokeAccessAndDelayToWholeSecond_When_TokenIsValid(
        int startMillisecond, int expectedDelayMs)
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, startMillisecond, TimeSpan.Zero));
        using TestHarness harness = await CreateHarnessAsync(fakeTime, OldEmail, OldEmail);

        ConfirmEmailChangeModel model = harness.CreateModel(UserId, $"  {NewEmail}  ", ValidToken);
        Task postTask = model.OnPostAsync(CancellationToken.None);

        Assert.False(postTask.IsCompleted);

        if (expectedDelayMs > 1)
        {
            fakeTime.Advance(TimeSpan.FromMilliseconds(expectedDelayMs - 1));
            Assert.False(postTask.IsCompleted);
        }

        fakeTime.Advance(TimeSpan.FromMilliseconds(1));
        await postTask;

        Assert.Equal(ConfirmationStep.Confirmed, model.Step);
        ApplicationUser updated = (await harness.FindUserFromDatabaseAsync(UserId))!;
        Assert.Equal(NewEmail, updated.Email);
        Assert.Equal(NewEmail, updated.UserName);
        harness.UserDetails.Verify(
            s => s.RevokeUserAccessAsync(
                new UserActionContext(CoopMarket.Services.Users.UserId.Create(UserId), null),
                CancellationToken.None),
            Times.Once);
    }

    [Fact]
    public async Task Should_PreserveCustomUserName_When_UserNameDiffersFromOldEmail()
    {
        const string customUserName = "alice_coop";
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, 999, TimeSpan.Zero));
        using TestHarness harness = await CreateHarnessAsync(fakeTime, OldEmail, customUserName);

        ConfirmEmailChangeModel model = harness.CreateModel(UserId, NewEmail, ValidToken);
        Task postTask = model.OnPostAsync(CancellationToken.None);

        Assert.False(postTask.IsCompleted);
        fakeTime.Advance(TimeSpan.FromMilliseconds(1));
        await postTask;

        Assert.Equal(ConfirmationStep.Confirmed, model.Step);
        ApplicationUser updated = (await harness.FindUserFromDatabaseAsync(UserId))!;
        Assert.Equal(NewEmail, updated.Email);
        Assert.Equal(customUserName, updated.UserName);
    }

    [Fact]
    public async Task Should_CancelTokenBoundaryDelay_When_CancellationTokenIsCanceled()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, 0, TimeSpan.Zero));
        using TestHarness harness = await CreateHarnessAsync(fakeTime, OldEmail, OldEmail);
        using var cts = new CancellationTokenSource();

        ConfirmEmailChangeModel model = harness.CreateModel(UserId, NewEmail, ValidToken);
        Task postTask = model.OnPostAsync(cts.Token);

        Assert.False(postTask.IsCompleted);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => postTask);
    }

    private static async Task<TestHarness> CreateHarnessAsync(
        FakeTimeProvider fakeTime, string email, string userName)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        DbContextOptions<ApplicationDbContext> dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        var db = new ApplicationDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();

        var identityOptions = new IdentityOptions();
        identityOptions.Tokens.ChangeEmailTokenProvider = TokenProviderName;

        var store = new UserStore<ApplicationUser, IdentityRole, ApplicationDbContext>(db);
        var userManager = new UserManager<ApplicationUser>(
            store,
            Options.Create(identityOptions),
            new PasswordHasher<ApplicationUser>(),
            [new UserValidator<ApplicationUser>()],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            Mock.Of<IServiceProvider>(),
            NullLogger<UserManager<ApplicationUser>>.Instance);
        userManager.RegisterTokenProvider(TokenProviderName, new StubTokenProvider(ValidToken));

        var userDetails = new Mock<IUserDetailsService>();
        userDetails.Setup(s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserAccessRevokeResult.Succeeded(0));

        var delivery = new EmailDeliveryService(
            Mock.Of<IEmailTransport>(), fakeTime, NullLogger<EmailDeliveryService>.Instance);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var emails = new AccountEmailSender(
            delivery, cache, Options.Create(new AccountOptions { ApplicationName = "CoopMarket" }));

        var harness = new TestHarness(connection, db, userManager, userDetails, delivery, cache, emails, fakeTime);
        await harness.SeedUserAsync(UserId, email, userName);
        return harness;
    }

    private sealed class TestHarness(
        SqliteConnection connection,
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        Mock<IUserDetailsService> userDetails,
        EmailDeliveryService delivery,
        MemoryCache cache,
        AccountEmailSender emails,
        FakeTimeProvider fakeTime) : IDisposable
    {
        public Mock<IUserDetailsService> UserDetails { get; } = userDetails;

        public async Task SeedUserAsync(string id, string email, string userName)
        {
            var user = new ApplicationUser
            {
                Id = id,
                Email = email,
                UserName = userName,
                EmailConfirmed = true
            };
            IdentityResult result = await userManager.CreateAsync(user);
            Assert.True(result.Succeeded);
        }

        public Task<ApplicationUser?> FindUserFromDatabaseAsync(string id) =>
            db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id);

        public ConfirmEmailChangeModel CreateModel(string? userId, string? email, string? rawToken)
        {
            var httpContext = new DefaultHttpContext();
            var routeData = new RouteData();
            routeData.Values["page"] = "/Account/ConfirmEmailChange";
            var modelState = new ModelStateDictionary();
            var pageContext =
                new PageContext(new ActionContext(httpContext, routeData, new PageActionDescriptor(), modelState))
                {
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
                };

            var urlHelper = new Mock<IUrlHelper>();
            urlHelper.SetupGet(u => u.ActionContext).Returns(pageContext);
            urlHelper.Setup(u => u.RouteUrl(It.IsAny<UrlRouteContext>())).Returns("/Account/Login");

            return new ConfirmEmailChangeModel(
                userManager,
                db,
                UserDetails.Object,
                Mock.Of<IClientStore>(),
                emails,
                Options.Create(new EmailOptions()),
                fakeTime)
            {
                PageContext = pageContext,
                Url = urlHelper.Object,
                UserId = userId,
                Email = email,
                Code = rawToken is null ? null : WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(rawToken))
            };
        }

        public void Dispose()
        {
            delivery.Dispose();
            cache.Dispose();
            userManager.Dispose();
            db.Dispose();
            connection.Dispose();
        }
    }

    private sealed class StubTokenProvider(string expectedToken) : IUserTwoFactorTokenProvider<ApplicationUser>
    {
        public Task<string> GenerateAsync(string purpose, UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(expectedToken);

        public Task<bool> ValidateAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(token == expectedToken);

        public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(false);
    }
}
