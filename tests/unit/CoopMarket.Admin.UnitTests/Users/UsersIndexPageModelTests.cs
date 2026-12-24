using System.Security.Claims;
using CoopMarket.Admin.UnitTests.Infrastructure;
using CoopMarket.Pages.Admin.Users;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace CoopMarket.Admin.UnitTests.Users;

/// <summary>
///     Unit tests for <see cref="IndexModel" /> handler logic, exercised directly
///     against a mocked <see cref="IUserListService" /> (no HTTP pipeline involved).
/// </summary>
public class UsersIndexPageModelTests
{
    private static Pagination DefaultPagination => Pagination.From(1, TestOptions.PageSize);

    private static ListResult<UserListItem> MakeResult(int pageNumber = 1, int pageSize = 10) => new()
    {
        Items = new[]
        {
            new UserListItem
            {
                Id = UserId.Create("u1"), UserName = "admin@example.com", Email = "admin@example.com",
                FullName = "Sys Admin", IsLockedOut = false, LockoutEnd = null
            }
        },
        TotalCount = 1,
        PageNumber = pageNumber,
        PageSize = pageSize
    };

    [Fact]
    public async Task OnGetAsync_NoQueryParameters_CallsServiceWithNullFilterAndFirstPage()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == null && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeResult());

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        await model.OnGetAsync(CancellationToken.None);

        mock.Verify(
            s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == null && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnGetAsync_FilterSpecified_PassesFilterToService()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == "admin" && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeResult());

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole) { Filter = "admin" };

        await model.OnGetAsync(CancellationToken.None);

        mock.Verify(
            s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == "admin" && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnGetAsync_ServiceReturnsResult_PopulatesUsersProperty()
    {
        ListResult<UserListItem> expected = MakeResult();
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.GetUsersAsync(It.IsAny<ListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        await model.OnGetAsync(CancellationToken.None);

        Assert.Same(expected, model.Users);
    }

    private static IndexModel CreateModel(IUserListService service, string? currentUserId = "admin")
    {
        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            currentUserId == null
                ? []
                : new[] { new Claim(ClaimTypes.NameIdentifier, currentUserId) },
            "test"));

        var modelState = new ModelStateDictionary();
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), modelState);
        var pageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
        };

        return new IndexModel(service, TestOptions.AdminConsole)
        {
            PageContext = pageContext,
            TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>())
        };
    }

    [Fact]
    public async Task OnPostUnlockAsync_ValidUserId_UnlocksUserAndRedirectsToPage()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(
                new UserActionContext(UserId.Create("u1"), UserId.Create("admin")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserUnlockResult.Succeeded);

        IndexModel model = CreateModel(mock.Object);

        IActionResult result = await model.OnPostUnlockAsync("u1", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.NotNull(model.StatusMessage);
        mock.Verify(s => s.UnlockUserAsync(
            new UserActionContext(UserId.Create("u1"), UserId.Create("admin")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnPostUnlockAsync_InvalidUserId_ReturnsNotFound()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(
                new UserActionContext(UserId.Create("invalid"), UserId.Create("admin")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserUnlockResult.NotFound);

        IndexModel model = CreateModel(mock.Object);

        IActionResult result = await model.OnPostUnlockAsync("invalid", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnPostUnlockAsync_SelfActionBlocked_ShowsErrorMessageAndRedirects()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(
                new UserActionContext(UserId.Create("admin"), UserId.Create("admin")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserUnlockResult.SelfActionBlocked);

        IndexModel model = CreateModel(mock.Object, currentUserId: "admin");

        IActionResult result = await model.OnPostUnlockAsync("admin", CancellationToken.None);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("You cannot unlock your own account.", model.ErrorMessage);
        Assert.Null(model.StatusMessage);
    }

    [Fact]
    public async Task OnPostUnlockAsync_IdentityOperationFails_ShowsOperatorErrorAndRedirects()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(
                new UserActionContext(UserId.Create("u1"), UserId.Create("admin")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserUnlockResult(
                UserUnlockStatus.Failed,
                new[] { "The lockout state could not be updated." }));

        IndexModel model = CreateModel(mock.Object);

        IActionResult result = await model.OnPostUnlockAsync("u1", CancellationToken.None);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains("could not be updated", model.StatusMessage);
    }
}