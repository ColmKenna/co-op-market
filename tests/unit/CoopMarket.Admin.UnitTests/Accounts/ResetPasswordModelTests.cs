using System.Text;
using CoopMarket.Accounts;
using CoopMarket.Configuration;
using CoopMarket.Data;
using CoopMarket.Pages.Account;
using CoopMarket.Services.Users;
using Duende.IdentityServer.Stores;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace CoopMarket.Admin.UnitTests.Accounts;

public sealed class ResetPasswordModelTests
{
    private const string TokenProviderName = "TestResetProvider";
    private const string UserId = "user-1";
    private const string ValidToken = "valid-reset-token";

    [Theory]
    [InlineData(0, 1000)]
    [InlineData(350, 650)]
    [InlineData(999, 1)]
    public async Task Should_DelayUntilNextWholeSecondOnTimeProvider_When_PasswordIsReset(
        int startMillisecond, int expectedDelayMs)
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, startMillisecond, TimeSpan.Zero));
        using TestHarness harness = CreateHarness(fakeTime);

        Task<IActionResult> postTask = harness.Model.OnPostAsync(CancellationToken.None);

        Assert.False(postTask.IsCompleted);

        if (expectedDelayMs > 1)
        {
            fakeTime.Advance(TimeSpan.FromMilliseconds(expectedDelayMs - 1));
            Assert.False(postTask.IsCompleted);
        }

        fakeTime.Advance(TimeSpan.FromMilliseconds(1));
        IActionResult result = await postTask;

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/Account/Login", redirect.Url);
        Assert.Contains("Your password was changed", harness.Model.SignInNotice);
    }

    [Fact]
    public async Task Should_CancelDelay_When_CancellationTokenIsCanceled()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, 0, TimeSpan.Zero));
        using TestHarness harness = CreateHarness(fakeTime);
        using var cts = new CancellationTokenSource();

        Task<IActionResult> postTask = harness.Model.OnPostAsync(cts.Token);

        Assert.False(postTask.IsCompleted);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => postTask);
    }

    private static TestHarness CreateHarness(FakeTimeProvider fakeTime)
    {
        var user = new ApplicationUser { Id = UserId, UserName = "member@example.com", Email = "member@example.com" };
        var store = new Mock<IUserPasswordStore<ApplicationUser>>();
        store.Setup(s => s.FindByIdAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        store.Setup(s => s.SetPasswordHashAsync(user, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        store.Setup(s => s.UpdateAsync(user, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdentityResult.Success);

        var identityOptions = new IdentityOptions();
        identityOptions.Tokens.PasswordResetTokenProvider = TokenProviderName;

        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().Options);
        var pauseNotifier = new SignInPauseNotifier(
            new HttpContextAccessor(),
            Mock.Of<LinkGenerator>(),
            null!,
            Options.Create(new EmailOptions()));

        var userManager = new AccountUserManager(
            store.Object,
            Options.Create(identityOptions),
            new PasswordHasher<ApplicationUser>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            Mock.Of<IServiceProvider>(),
            NullLogger<UserManager<ApplicationUser>>.Instance,
            db,
            pauseNotifier,
            fakeTime);

        userManager.RegisterTokenProvider(TokenProviderName, new StubTokenProvider(ValidToken));

        var userDetails = new Mock<IUserDetailsService>();
        userDetails.Setup(s => s.RevokeUserAccessAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserAccessRevokeResult.Succeeded(0));

        var httpContext = new DefaultHttpContext();
        var routeData = new RouteData();
        routeData.Values["page"] = "/Account/ResetPassword";
        var modelState = new ModelStateDictionary();
        var pageContext =
            new PageContext(new ActionContext(httpContext, routeData, new PageActionDescriptor(), modelState))
            {
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
            };

        var urlHelper = new Mock<IUrlHelper>();
        urlHelper.SetupGet(u => u.ActionContext).Returns(pageContext);
        urlHelper.Setup(u => u.RouteUrl(It.IsAny<UrlRouteContext>()))
            .Returns("/Account/Login");

        var model = new ResetPasswordModel(userManager, Mock.Of<IClientStore>(), userDetails.Object, fakeTime)
        {
            PageContext = pageContext,
            TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>()),
            Url = urlHelper.Object,
            UserId = UserId,
            Code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(ValidToken)),
            Input = new NewPasswordInput { Password = "NewPassword123!", ConfirmPassword = "NewPassword123!" }
        };

        return new TestHarness(model, userManager, db);
    }

    private sealed class TestHarness(ResetPasswordModel model, AccountUserManager userManager, ApplicationDbContext db) : IDisposable
    {
        public ResetPasswordModel Model { get; } = model;

        public void Dispose()
        {
            userManager.Dispose();
            db.Dispose();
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
