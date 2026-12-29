using System.Net;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Pages;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;

namespace CoopMarket.Api.UnitTests;

public sealed class PageModelApiExtensionsTests
{
    [Fact]
    public async Task Should_RedirectToIndex_When_OwnProfileGuardHasNoDisplayName()
    {
        StubPageModel page = CreatePageModel();
        bool apiFailed = false;
        using var handler = new StubHandler(_ => throw new InvalidOperationException("Should not call API"));
        CoopMarketApiClient apiClient = CreateApiClient(handler);

        IActionResult? action = await page.EnsureOwnProfileOrFailAsync(
            apiClient, failed => apiFailed = failed, CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(action);
        Assert.Equal("/Index", redirect.PageName);
        Assert.False(apiFailed);
    }

    [Fact]
    public async Task Should_SetApiFailedAndReturnPage_When_OwnProfileGuardApiCallFails()
    {
        StubPageModel page = CreatePageModel(nickname: "Ally");
        bool apiFailed = false;
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        CoopMarketApiClient apiClient = CreateApiClient(handler);

        IActionResult? action = await page.EnsureOwnProfileOrFailAsync(
            apiClient, failed => apiFailed = failed, CancellationToken.None);

        Assert.IsType<PageResult>(action);
        Assert.True(apiFailed);
    }

    [Fact]
    public async Task Should_ReturnNull_When_OwnProfileGuardSucceeds()
    {
        StubPageModel page = CreatePageModel(nickname: "Ally");
        bool apiFailed = false;
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"id":"11111111-1111-1111-1111-111111111111","displayName":"Ally","joinedAtUtc":"2026-01-01T00:00:00Z","area":"Cork","isYou":true,"distanceKm":null}""",
                Encoding.UTF8,
                "application/json")
        });
        CoopMarketApiClient apiClient = CreateApiClient(handler);

        IActionResult? action = await page.EnsureOwnProfileOrFailAsync(
            apiClient, failed => apiFailed = failed, CancellationToken.None);

        Assert.Null(action);
        Assert.False(apiFailed);
    }

    [Fact]
    public void Should_Set404AndReturnFalse_When_MissingStatusIsNotFound()
    {
        StubPageModel page = CreatePageModel();

        bool apiFailed = page.SetMissingStatus(HttpStatusCode.NotFound);

        Assert.False(apiFailed);
        Assert.Equal(StatusCodes.Status404NotFound, page.Response.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public void Should_Set503AndReturnTrue_When_MissingStatusIsNotNotFound(HttpStatusCode? status)
    {
        StubPageModel page = CreatePageModel();

        bool apiFailed = page.SetMissingStatus(status);

        Assert.True(apiFailed);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, page.Response.StatusCode);
    }

    [Fact]
    public async Task Should_InvokeOnSuccess_When_FinishMutationResultHasValue()
    {
        StubPageModel page = CreatePageModel();
        bool reloaded = false;
        var result = new ApiResult<Done>(HttpStatusCode.NoContent, new Done(), null);

        IActionResult action = await page.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => page.RedirectToPage("/Target"),
                ReloadAsync = () =>
                {
                    reloaded = true;
                    return Task.FromResult<IActionResult>(page.Page());
                }
            });

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(action);
        Assert.Equal("/Target", redirect.PageName);
        Assert.False(reloaded);
    }

    [Fact]
    public async Task Should_RedirectToAccessDenied_When_FinishMutationIsForbidden()
    {
        StubPageModel page = CreatePageModel();
        var result = new ApiResult<Done>(HttpStatusCode.Forbidden, null, null);

        IActionResult action = await page.FinishMutationAsync(
            result,
            new MutationReloadOptions
            {
                OnSuccess = () => page.RedirectToPage("/Target"),
                ReloadAsync = () => Task.FromResult<IActionResult>(page.Page())
            });

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(action);
        Assert.Equal("/Account/AccessDenied", redirect.PageName);
    }

    [Fact]
    public async Task Should_ReloadAndReportConflictAndValidationErrors_When_FinishMutationFails()
    {
        StubPageModel conflictPage = CreatePageModel();
        conflictPage.ModelState.AddModelError("stale", "old");
        bool observedConflict = false;
        bool observedApiFailed = true;
        var conflictResult = new ApiResult<Done>(HttpStatusCode.Conflict, null, null);

        Assert.IsType<PageResult>(await conflictPage.FinishMutationAsync(
            conflictResult,
            new MutationReloadOptions
            {
                OnSuccess = () => conflictPage.RedirectToPage("/Target"),
                ReloadAsync = () => Task.FromResult<IActionResult>(conflictPage.Page()),
                OnFailure = (isConflict, apiFailed) =>
                {
                    observedConflict = isConflict;
                    observedApiFailed = apiFailed;
                },
                ClearModelState = true
            }));

        Assert.True(observedConflict);
        Assert.False(observedApiFailed);
        Assert.Empty(conflictPage.ModelState);

        StubPageModel validationPage = CreatePageModel();
        var badRequest = new ApiResult<Done>(
            HttpStatusCode.BadRequest,
            null,
            new Dictionary<string, string[]> { ["Text"] = ["Required."] });
        bool validationApiFailed = true;

        Assert.IsType<PageResult>(await validationPage.FinishMutationAsync(
            badRequest,
            new MutationReloadOptions
            {
                OnSuccess = () => validationPage.RedirectToPage("/Target"),
                ReloadAsync = () => Task.FromResult<IActionResult>(validationPage.Page()),
                OnFailure = (_, apiFailed) => validationApiFailed = apiFailed
            }));

        Assert.False(validationApiFailed);
        Assert.True(validationPage.ModelState.ContainsKey("Text"));
    }

    [Fact]
    public async Task Should_FlashTempDataAndHandleFailures_When_UsingTempDataOverload()
    {
        StubPageModel okPage = CreatePageModel();
        var okResult = new ApiResult<Done>(HttpStatusCode.NoContent, new Done(), null);
        RedirectToPageResult okRedirect = Assert.IsType<RedirectToPageResult>(await okPage.FinishMutationAsync(
            okResult,
            new MutationRedirectOptions<Done>
            {
                SuccessMessage = "Saved.",
                ReloadAsync = () => Task.CompletedTask,
                SetApiFailed = _ => { },
                RouteValues = new { pageNumber = 2 }
            }));
        Assert.Equal("Saved.", okPage.TempData["StatusMessage"]);
        Assert.Equal(2, okRedirect.RouteValues!["pageNumber"]);

        StubPageModel conflictPage = CreatePageModel();
        var conflictResult = new ApiResult<Done>(HttpStatusCode.Conflict, null, null);
        Assert.IsType<RedirectToPageResult>(await conflictPage.FinishMutationAsync(
            conflictResult,
            new MutationRedirectOptions<Done>
            {
                SuccessMessage = "Saved.",
                ReloadAsync = () => Task.CompletedTask,
                SetApiFailed = _ => { },
                ConflictMessage = "Already changed."
            }));
        Assert.Equal("Already changed.", conflictPage.TempData["ErrorMessage"]);

        StubPageModel failPage = CreatePageModel();
        bool beforeReloadCalled = false;
        bool reloadCalled = false;
        bool apiFailed = false;
        var failResult = new ApiResult<Done>(HttpStatusCode.ServiceUnavailable, null, null);
        Assert.IsType<PageResult>(await failPage.FinishMutationAsync(
            failResult,
            new MutationRedirectOptions<Done>
            {
                SuccessMessage = "Saved.",
                ReloadAsync = () =>
                {
                    reloadCalled = true;
                    return Task.CompletedTask;
                },
                SetApiFailed = failed => apiFailed = failed,
                BeforeReload = () => beforeReloadCalled = true
            }));
        Assert.True(beforeReloadCalled);
        Assert.True(reloadCalled);
        Assert.True(apiFailed);
    }

    private static StubPageModel CreatePageModel(string? nickname = null)
    {
        var httpContext = new DefaultHttpContext();
        if (nickname is not null)
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("nickname", nickname)], "Test"));

        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), new ModelStateDictionary());
        var page = new StubPageModel
        {
            PageContext = new PageContext(actionContext)
            {
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), actionContext.ModelState)
            },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };
        return page;
    }

    private static CoopMarketApiClient CreateApiClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class StubPageModel : PageModel;

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private Dictionary<string, object?> _data = [];

        public IDictionary<string, object?> LoadTempData(HttpContext context) => _data;

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) =>
            _data = new Dictionary<string, object?>(values);
    }
}
