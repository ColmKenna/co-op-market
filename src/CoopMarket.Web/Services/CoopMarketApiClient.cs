using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Polly;

namespace CoopMarket.Web.Services;

public sealed record MemberDto(Guid Id, string DisplayName, DateTimeOffset JoinedAtUtc, string? Area, bool IsYou);

/// <summary>What a listing offers: something to lend, or food to give away.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListingKind>))]
public enum ListingKind
{
    Item,
    Produce
}

/// <param name="HasExpired">Whether it is produce past its date, which people can no longer find.</param>
public sealed record ListingSummaryDto(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool HasExpired, Guid PhotoId);

/// <summary>What a member typed about a listing.</summary>
public sealed record ListingInput(
    string? Title, string? Description, string? Quantity, string? UseBy, string? Place, IReadOnlyList<IFormFile> Photos,
    IReadOnlyList<Guid> KeepPhotos);

public sealed record NearbyListingDto(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid PhotoId,
    string MemberName);

/// <param name="Place">The place's full name, however it was typed.</param>
/// <param name="Listings">One page, nearest first.</param>
/// <param name="HasMore">Whether another page follows.</param>
public sealed record NearbyDto(string Place, IReadOnlyList<NearbyListingDto> Listings, bool HasMore);

public sealed record ListingDto(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds, Guid MemberId, string MemberName, bool IsYours);

/// <summary>An answer that carries nothing but its status.</summary>
public sealed record Done
{
    public static readonly Done Value = new();
}

/// <param name="Status"><see langword="null" /> when the API could not be reached.</param>
/// <param name="Value">The answer, or null when the request failed.</param>
/// <param name="Errors">What to correct, by field, when the status is 400.</param>
public sealed record ApiResult<T>(
    HttpStatusCode? Status, T? Value, IReadOnlyDictionary<string, string[]>? Errors = null) where T : class;

/// <summary>Calls <c>CoopMarket.Api</c> as the signed-in user, or as nobody for a visitor.</summary>
public sealed class CoopMarketApiClient(HttpClient httpClient)
{
    /// <summary>Creates the signed-in member's profile the first time, and returns it unchanged after that.</summary>
    public Task<ApiResult<MemberDto>> EnsureOwnProfileAsync(string displayName, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me", new { displayName }, token), cancellationToken);

    public Task<ApiResult<MemberDto>> GetMemberAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(token => httpClient.GetAsync($"/api/v1/members/{id}", token), cancellationToken);

    public Task<ApiResult<MemberDto>> SetAreaAsync(string? place, CancellationToken cancellationToken) =>
        SendAsync<MemberDto>(
            token => httpClient.PutAsJsonAsync("/api/v1/members/me/area", new { place }, token), cancellationToken);

    /// <summary>The names of the places people can choose from.</summary>
    public Task<ApiResult<string[]>> GetPlacesAsync(CancellationToken cancellationToken) =>
        SendAsync<string[]>(token => httpClient.GetAsync("/api/v1/places", token), cancellationToken);

    public Task<ApiResult<ListingSummaryDto[]>> GetListingsAsync(Guid memberId, CancellationToken cancellationToken) =>
        SendAsync<ListingSummaryDto[]>(
            token => httpClient.GetAsync($"/api/v1/listings?memberId={memberId}", token), cancellationToken);

    public Task<ApiResult<NearbyDto>> GetNearbyAsync(
        string place, int radiusKm, ListingKind? kind, int page, CancellationToken cancellationToken) =>
        SendAsync<NearbyDto>(
            token => httpClient.GetAsync(
                $"/api/v1/listings/nearby?place={Uri.EscapeDataString(place)}&radiusKm={radiusKm}&page={page}" +
                (kind is null ? "" : $"&kind={kind}"), token),
            cancellationToken);

    public Task<ApiResult<ListingDto>> GetListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ListingDto>(token => httpClient.GetAsync($"/api/v1/listings/{id}", token), cancellationToken);

    /// <returns>A JPEG file.</returns>
    public Task<ApiResult<byte[]>> GetPhotoAsync(Guid listingId, Guid photoId, CancellationToken cancellationToken) =>
        SendAsync<byte[]>(
            token => httpClient.GetAsync($"/api/v1/listings/{listingId}/photos/{photoId}", token),
            async (content, token) => await content.ReadAsByteArrayAsync(token), cancellationToken);

    /// <summary>Publishes a listing. Sending the same ID again changes nothing, so it is safe to repeat.</summary>
    public Task<ApiResult<Done>> PublishListingAsync(
        Guid id, ListingKind kind, ListingInput input, CancellationToken cancellationToken) =>
        SendFormAsync($"/api/v1/listings/{id}", input, [("kind", kind.ToString())], cancellationToken);

    /// <summary>Replaces what a listing says, and its photos except those to keep.</summary>
    public Task<ApiResult<Done>> EditListingAsync(Guid id, ListingInput input, CancellationToken cancellationToken) =>
        SendFormAsync(
            $"/api/v1/listings/{id}/details", input,
            input.KeepPhotos.Select(photo => ("keepPhotos", photo.ToString())), cancellationToken);

    public Task<ApiResult<Done>> SetAvailabilityAsync(Guid id, bool isAvailable, CancellationToken cancellationToken) =>
        SendAsync(
            token => httpClient.PutAsJsonAsync($"/api/v1/listings/{id}/availability", new { isAvailable }, token),
            Nothing, cancellationToken);

    public Task<ApiResult<Done>> DeleteListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/listings/{id}", token), Nothing, cancellationToken);

    private Task<ApiResult<Done>> SendFormAsync(
        string address, ListingInput input, IEnumerable<(string Name, string Value)> others,
        CancellationToken cancellationToken) =>
        SendAsync(
            async token =>
            {
                using var form = new MultipartFormDataContent();
                foreach ((string name, string? value) in others.Select(field => (field.Name, (string?)field.Value)).Concat(
                         [
                             ("title", input.Title), ("description", input.Description), ("quantity", input.Quantity),
                             ("useBy", input.UseBy), ("place", input.Place)
                         ]))
                    form.Add(new StringContent(value ?? ""), name);
                foreach (IFormFile photo in input.Photos)
                {
                    // In memory, because the call may be repeated and a stream can be read only once.
                    using var copy = new MemoryStream();
                    await photo.CopyToAsync(copy, token);
                    var file = new ByteArrayContent(copy.ToArray());
                    file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    form.Add(file, "photos", "photo");
                }

                return await httpClient.PutAsync(address, form, token);
            },
            Nothing, cancellationToken);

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
