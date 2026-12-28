using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Polly;

namespace CoopMarket.Web.Services;

/// <summary>Calls <c>CoopMarket.Api</c> as the signed-in user, or as nobody for a visitor.</summary>
public sealed partial class CoopMarketApiClient(
    HttpClient httpClient,
    PlacesCache? placesCache = null,
    OwnProfileCache? ownProfileCache = null,
    CommerceProfileCache? commerceProfileCache = null,
    CartCount? cartCount = null)
{
    private async Task<StreamedResponse> StreamAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        try
        {
            response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return new StreamedResponse(response.StatusCode, response);

            if (response.IsSuccessStatusCode)
            {
                Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return new StreamedResponse(response.StatusCode, response, stream);
            }

            HttpStatusCode status = response.StatusCode;
            response.Dispose();
            return new StreamedResponse(status);
        }
        catch (Exception error) when (error is HttpRequestException or ExecutionRejectedException)
        {
            response?.Dispose();
            return new StreamedResponse(null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            response?.Dispose();
            return new StreamedResponse(null);
        }
        catch
        {
            response?.Dispose();
            throw;
        }
    }

    private static async Task AddPhotosAsync(
        MultipartFormDataContent form, IEnumerable<IFormFile> photos, CancellationToken cancellationToken)
    {
        foreach (IFormFile photo in photos)
        {
            // In memory, because the call may be repeated and a stream can be read only once.
            using var copy = new MemoryStream();
            await photo.CopyToAsync(copy, cancellationToken);
            var file = new ByteArrayContent(copy.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "photos", "photo");
        }
    }

    private static Task<Done?> Nothing(HttpContent content, CancellationToken cancellationToken) =>
        Task.FromResult<Done?>(Done.Value);

    private static Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken) where T : class =>
        SendAsync(send, (content, token) => content.ReadFromJsonAsync<T>(token), cancellationToken);

    private static async Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, Func<HttpContent, CancellationToken, Task<T?>> read,
        CancellationToken cancellationToken) where T : class
    {
        try
        {
            using HttpResponseMessage response = await send(cancellationToken);
            return new ApiResult<T>(
                response.StatusCode,
                response.IsSuccessStatusCode ? await read(response.Content, cancellationToken) : null,
                response.StatusCode == HttpStatusCode.BadRequest
                    ? (await response.Content.ReadFromJsonAsync<Problem>(cancellationToken))?.Errors
                    : null);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or ExecutionRejectedException)
        {
            return new ApiResult<T>(null, null);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResult<T>(null, null);
        }
    }

    private sealed record Problem(Dictionary<string, string[]>? Errors);
}
