namespace CoopMarket.Web.Services;

public sealed partial class CoopMarketApiClient
{
    public Task<ApiResult<MemberListingsDto>> GetListingsAsync(Guid memberId, int page, CancellationToken cancellationToken) =>
        SendAsync<MemberListingsDto>(
            token => httpClient.GetAsync($"/api/v1/listings?memberId={memberId}&page={page}", token), cancellationToken);

    public Task<ApiResult<ListingInterestDto[]>> GetListingInterestsAsync(CancellationToken cancellationToken) =>
        SendAsync<ListingInterestDto[]>(
            token => httpClient.GetAsync("/api/v1/listings/interests", token), cancellationToken);

    public Task<ApiResult<Done>> RegisterInterestAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.PutAsync($"/api/v1/listings/{id}/interest", content: null, token), Nothing, cancellationToken);

    public Task<ApiResult<Done>> WithdrawInterestAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync(token => httpClient.DeleteAsync($"/api/v1/listings/{id}/interest", token), Nothing, cancellationToken);

    public Task<ApiResult<NearbyDto>> GetNearbyAsync(
        string place, int radiusKm, ListingKind? kind, bool availableOnly, int page, CancellationToken cancellationToken) =>
        SendAsync<NearbyDto>(
            token => httpClient.GetAsync(
                $"/api/v1/listings/nearby?place={Uri.EscapeDataString(place)}&radiusKm={radiusKm}&page={page}" +
                (kind is null ? "" : $"&kind={kind}") + (availableOnly ? "&availableOnly=true" : ""), token),
            cancellationToken);

    public Task<ApiResult<ListingDto>> GetListingAsync(Guid id, CancellationToken cancellationToken) =>
        SendAsync<ListingDto>(token => httpClient.GetAsync($"/api/v1/listings/{id}", token), cancellationToken);

    /// <summary>Streams a listing photo from the API without buffering the full image in memory.</summary>
    public Task<StreamedResponse> GetPhotoAsync(
        Guid listingId, Guid photoId, string? ifNoneMatch, CancellationToken cancellationToken) =>
        StreamImageAsync($"/api/v1/listings/{listingId}/photos/{photoId}", ifNoneMatch, cancellationToken);

    private async Task<StreamedResponse> StreamImageAsync(string path, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (!string.IsNullOrWhiteSpace(ifNoneMatch))
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await StreamAsync(request, cancellationToken);
    }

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
                             ("useBy", input.UseBy), ("place", input.Place), ("availabilityDescription", input.AvailabilityDescription)
                         ]))
                    form.Add(new StringContent(value ?? ""), name);
                AddPhotos(form, input.Photos, token);
                return await httpClient.PutAsync(address, form, token);
            },
            Nothing, cancellationToken);
}
