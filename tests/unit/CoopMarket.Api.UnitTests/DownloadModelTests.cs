using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using CoopMarket.Web.Pages.Account;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;

namespace CoopMarket.Api.UnitTests;

public sealed class DownloadModelTests
{
    [Fact]
    public async Task Should_CallExportOnlyOnce_When_ExistingMemberDownloadsData()
    {
        var calls = new ConcurrentQueue<string>();
        using var handler = new StubHandler(request =>
        {
            calls.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return ZipResponse();
        });
        DownloadModel model = CreateModel(handler);

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        var file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("application/zip", file.ContentType);
        Assert.Equal("coop-market-data-2026-07-01.zip", file.FileDownloadName);
        Assert.Equal("no-store", model.Response.Headers.CacheControl.ToString());
        Assert.Equal(["POST /api/v1/members/me/export"], calls.ToArray());
    }

    [Fact]
    public async Task Should_EnsureProfileAndRetryOnce_When_FirstExportReturnsNotFound()
    {
        var calls = new ConcurrentQueue<string>();
        int exportAttempts = 0;
        using var handler = new StubHandler(request =>
        {
            string entry = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            calls.Enqueue(entry);
            return entry switch
            {
                "POST /api/v1/members/me/export" when Interlocked.Increment(ref exportAttempts) == 1 =>
                    new HttpResponseMessage(HttpStatusCode.NotFound),
                "PUT /api/v1/members/me" =>
                    new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """{"id":"11111111-1111-1111-1111-111111111111","displayName":"Ally","joinedAtUtc":"2026-07-01T00:00:00Z","area":null,"isYou":true,"distanceKm":null}""",
                            Encoding.UTF8, "application/json")
                    },
                "POST /api/v1/members/me/export" => ZipResponse(),
                _ => throw new InvalidOperationException($"Unexpected call: {entry}")
            };
        });
        DownloadModel model = CreateModel(handler);

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        var file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("application/zip", file.ContentType);
        Assert.Equal(
            ["POST /api/v1/members/me/export", "PUT /api/v1/members/me", "POST /api/v1/members/me/export"],
            calls.ToArray());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Should_NotCallEnsureOwnProfile_When_ExportReturnsNonNotFoundError(HttpStatusCode status)
    {
        var calls = new ConcurrentQueue<string>();
        using var handler = new StubHandler(request =>
        {
            calls.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return new HttpResponseMessage(status);
        });
        DownloadModel model = CreateModel(handler);

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        Assert.Equal(["POST /api/v1/members/me/export"], calls.ToArray());
        if (status == HttpStatusCode.Forbidden)
        {
            var redirect = Assert.IsType<RedirectToPageResult>(result);
            Assert.Equal("/Account/AccessDenied", redirect.PageName);
        }
        else
        {
            Assert.IsType<PageResult>(result);
            Assert.Equal(status == HttpStatusCode.Unauthorized, model.SignInExpired);
            Assert.Equal(status == HttpStatusCode.Conflict, model.IsRunning);
            Assert.Equal(status == HttpStatusCode.ServiceUnavailable, model.ApiFailed);
        }
    }

    private static DownloadModel CreateModel(HttpMessageHandler handler)
    {
        var apiClient = new CoopMarketApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://coopmarket.test") });
        var model = new DownloadModel(apiClient, TimeProvider.System);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("nickname", "Ally")], "Test"))
        };
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), new ModelStateDictionary());
        model.PageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), actionContext.ModelState)
        };
        return model;
    }

    private static HttpResponseMessage ZipResponse()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0x50, 0x4B, 0x05, 0x06])
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileName = "coop-market-data-2026-07-01.zip"
        };
        return response;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
