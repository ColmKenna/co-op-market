using System.Net;
using System.Net.Http.Json;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace CoopMarket.Api.UnitTests;

internal sealed class CataloguePageTestClient : IDisposable
{
    private readonly HttpClient _client;

    public CataloguePageTestClient(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _client = new HttpClient(new Handler(respond)) { BaseAddress = new Uri("https://coopmarket.test") };
        Api = new CoopMarketApiClient(_client);
    }

    public CoopMarketApiClient Api { get; }

    public static T Page<T>(T model, string query = "") where T : PageModel
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString(query);
        model.PageContext = new PageContext { HttpContext = context };
        model.TempData = new TempDataDictionary(context, new TempDataProvider());
        return model;
    }

    public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(value) };

    public void Dispose() => _client.Dispose();

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class TempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object?> LoadTempData(HttpContext context) => new Dictionary<string, object?>();
        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) { }
    }
}
