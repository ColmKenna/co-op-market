using System.Net;
using System.Text;
using CoopMarket.Web.Services;
using Microsoft.AspNetCore.Http;

namespace CoopMarket.Api.UnitTests;

public sealed class PhotoUploadStreamingTests
{
    [Fact]
    public async Task Multipart_resends_read_shared_form_file_streams_in_sequence()
    {
        using var source = new MemoryStream("firstsecond"u8.ToArray());
        IFormFile[] photos =
        [
            new FormFile(source, 0, 5, "photos", "a.jpg"),
            new FormFile(source, 5, 6, "photos", "b.jpg")
        ];
        using var client = new HttpClient(new RetryHandler(source)) { BaseAddress = new Uri("https://coopmarket.test") };
        var api = new CoopMarketApiClient(client);
        var result = await api.UploadProductImagesAsync(Guid.NewGuid(), "version", photos, CancellationToken.None);

        Assert.Equal(HttpStatusCode.NoContent, result.Status);
    }

    private sealed class RetryHandler(Stream source) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(0, source.Position);
            var form = Assert.IsType<MultipartFormDataContent>(request.Content);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var buffer = new MemoryStream();
                await form.CopyToAsync(buffer, token);
                string body = Encoding.ASCII.GetString(buffer.ToArray());
                Assert.Contains("\r\nfirst\r\n", body);
                Assert.Contains("\r\nsecond\r\n", body);
                Assert.Equal(form.Headers.ContentLength, buffer.Length);
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
