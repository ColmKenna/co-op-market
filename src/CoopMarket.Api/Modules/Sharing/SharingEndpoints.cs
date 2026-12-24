using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;
using Microsoft.AspNetCore.Mvc;

namespace CoopMarket.Api.Modules.Sharing;

internal static class SharingEndpoints
{
    /// <summary>Reaches from any place on the island to any other.</summary>
    internal const int MaxRadiusKm = 500;

    private const int MaxPage = 1000;
    private const long MaxRequestBytes = (Listing.MaxPhotos * (long)PhotoCleaner.MaxUploadBytes) + (1024 * 1024);

    public static void MapSharingEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder listings = app.MapGroup("/api/v1/listings")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(SharingModule.Name);

        listings.MapGet("/", GetByMemberAsync);
        listings.MapGet("/nearby", GetNearbyAsync).AllowAnonymous();
        listings.MapGet("/{id:guid}", GetAsync).AllowAnonymous();
        listings.MapGet("/{id:guid}/photos/{photoId:guid}", GetPhotoAsync).AllowAnonymous();
        listings.MapPut("/{id:guid}", PublishAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery(); // callers send a token, not a cookie
        listings.MapPut("/{id:guid}/availability", SetAvailabilityAsync);
        listings.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static async Task<IResult> GetByMemberAsync(Guid memberId, Listings listings, CancellationToken cancellationToken) =>
        Results.Ok((await listings.FindByMemberAsync(memberId, cancellationToken))
            .Select(listing => new ListingSummaryResponse(
                listing.Id, listing.Title, listing.Area, listing.IsAvailable, listing.PhotoIds[0])));

    private static async Task<IResult> GetNearbyAsync(
        string? place, int radiusKm, int? page, Listings listings, IMemberDirectory members, PlaceDirectory places,
        CancellationToken cancellationToken)
    {
        Area? centre = places.Find(place);
        var errors = new Dictionary<string, string[]>();
        if (centre is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        if (radiusKm is < 1 or > MaxRadiusKm)
            errors["radiusKm"] = [$"Choose a distance of 1 to {MaxRadiusKm} km."];
        if (page is < 1 or > MaxPage)
            errors["page"] = [$"Choose a page from 1 to {MaxPage}."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        (IReadOnlyList<NearbyListing> found, bool hasMore) =
            await listings.FindNearbyAsync(centre!, radiusKm, page ?? 1, cancellationToken);
        Dictionary<Guid, string> names =
            await members.FindNamesAsync([.. found.Select(listing => listing.MemberId).Distinct()], cancellationToken);

        return Results.Ok(new NearbyResponse(
            centre!.Name,
            [
                .. found.Where(listing => names.ContainsKey(listing.MemberId)).Select(listing => new NearbyListingResponse(
                    listing.Id, listing.Title, listing.Area, listing.DistanceKm, listing.PhotoId, names[listing.MemberId]))
            ],
            hasMore));
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await listings.FindAsync(id, cancellationToken) is not { } listing ||
            await members.FindAsync(listing.MemberId, cancellationToken) is not { } member)
            return Results.NotFound();

        return Results.Ok(new ListingResponse(
            listing.Id, listing.Title, listing.Description, listing.Area, listing.IsAvailable, listing.PublishedAtUtc,
            listing.PhotoIds, member.Id, member.DisplayName,
            await FindMemberIdAsync(user, members, cancellationToken) == member.Id));
    }

    private static async Task<IResult> GetPhotoAsync(
        Guid id, Guid photoId, Listings listings, CancellationToken cancellationToken) =>
        await listings.FindPhotoAsync(id, photoId, cancellationToken) is { } photo
            ? Results.Bytes(photo, "image/jpeg")
            : Results.NotFound();

    private static async Task<IResult> PublishAsync(
        Guid id, [FromForm] string? title, [FromForm] string? description, [FromForm] string? place,
        IFormFileCollection photos, ClaimsPrincipal user, Listings listings, IMemberDirectory members, PlaceDirectory places,
        PhotoCleaner cleaner, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await FindMemberIdAsync(user, members, cancellationToken) is not { } memberId)
            return Results.Forbid();

        title = title?.Trim() ?? "";
        description = description?.Trim() ?? "";
        Area? area = places.Find(place);
        var errors = new Dictionary<string, string[]>();
        if (title.Length is 0 or > Listing.TitleMaxLength)
            errors["title"] = [$"Enter a title of up to {Listing.TitleMaxLength} characters."];
        if (description.Length is 0 or > Listing.DescriptionMaxLength)
            errors["description"] = [$"Enter a description of up to {Listing.DescriptionMaxLength} characters."];
        if (area is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        if (photos.Count is 0 or > Listing.MaxPhotos)
            errors["photos"] = [$"Add 1 to {Listing.MaxPhotos} photos."];
        else if (photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors["photos"] = [$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."];

        var cleaned = new List<ListingPhoto>();
        if (errors.Count == 0)
            foreach (IFormFile photo in photos)
            {
                await using Stream upload = photo.OpenReadStream();
                if (await cleaner.CleanAsync(upload, cancellationToken) is not { } content)
                {
                    errors["photos"] = ["One of the files isn't a photo we can use. Choose JPEG, PNG or WebP photos."];
                    break;
                }

                cleaned.Add(new ListingPhoto { Position = cleaned.Count, Content = content });
            }

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        await listings.PublishAsync(
            new Listing
            {
                Id = id,
                MemberId = memberId,
                Title = title,
                Description = description,
                Area = area!,
                PublishedAtUtc = clock.GetUtcNow(),
                Photos = cleaned
            },
            cancellationToken);

        // An ID that was already taken by someone else must not look like success.
        return (await listings.FindAsync(id, cancellationToken))?.MemberId == memberId ? Results.NoContent() : Results.Conflict();
    }

    private static Task<IResult> SetAvailabilityAsync(
        Guid id, SetAvailabilityRequest request, ClaimsPrincipal user, Listings listings, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ChangeOwnAsync(
            id, user, listings, members, () => listings.SetAvailabilityAsync(id, request.IsAvailable, cancellationToken),
            cancellationToken);

    private static Task<IResult> DeleteAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, CancellationToken cancellationToken) =>
        ChangeOwnAsync(id, user, listings, members, () => listings.DeleteAsync(id, cancellationToken), cancellationToken);

    private static async Task<IResult> ChangeOwnAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, Func<Task> change,
        CancellationToken cancellationToken)
    {
        if (await listings.FindAsync(id, cancellationToken) is not { } listing)
            return Results.NotFound();
        if (await FindMemberIdAsync(user, members, cancellationToken) != listing.MemberId)
            return Results.Forbid();

        await change();
        return Results.NoContent();
    }

    private static async Task<Guid?> FindMemberIdAsync(
        ClaimsPrincipal user, IMemberDirectory members, CancellationToken cancellationToken) =>
        user.FindFirstValue("sub") is { Length: > 0 } accountId
            ? await members.FindIdAsync(accountId, cancellationToken)
            : null;
}

internal sealed record SetAvailabilityRequest(bool IsAvailable);

internal sealed record ListingSummaryResponse(Guid Id, string Title, string Area, bool IsAvailable, Guid PhotoId);

internal sealed record NearbyListingResponse(
    Guid Id, string Title, string Area, int DistanceKm, Guid PhotoId, string MemberName);

internal sealed record NearbyResponse(string Place, IReadOnlyList<NearbyListingResponse> Listings, bool HasMore);

internal sealed record ListingResponse(
    Guid Id, string Title, string Description, string Area, bool IsAvailable, DateTimeOffset PublishedAtUtc,
    IReadOnlyList<Guid> PhotoIds, Guid MemberId, string MemberName, bool IsYours);
