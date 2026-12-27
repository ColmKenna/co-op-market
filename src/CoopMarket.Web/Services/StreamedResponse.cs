using System.Net;

namespace CoopMarket.Web.Services;

/// <summary>A file that the API is still sending. Dispose after streaming completes.</summary>
public sealed class StreamedResponse : IDisposable
{
    private readonly HttpResponseMessage? _response;

    public StreamedResponse(HttpStatusCode? status, HttpResponseMessage? response = null, Stream? content = null)
    {
        Status = status;
        _response = response;
        Content = content;
    }

    public HttpStatusCode? Status { get; }
    public Stream? Content { get; }
    public string? ContentType => _response?.Content.Headers.ContentType?.ToString();
    public string? FileName => _response?.Content.Headers.ContentDisposition?.FileName?.Trim('"');
    public string? ETag => _response?.Headers.ETag?.ToString();
    public string? CacheControl => _response?.Headers.CacheControl?.ToString();

    public void Dispose()
    {
        Content?.Dispose();
        _response?.Dispose();
    }
}
