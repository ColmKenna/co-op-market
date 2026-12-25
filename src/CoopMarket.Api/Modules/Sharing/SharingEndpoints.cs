using System.Globalization;
using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Photos;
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
        listings.MapPut("/{id:guid}/details", EditAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .DisableAntiforgery();
        listings.MapPut("/{id:guid}/availability", SetAvailabilityAsync);
        listings.MapDelete("/{id:guid}", DeleteAsync).AllowWhileSuspended();
    }

    private static async Task<IResult> GetByMemberAsync(
        Guid memberId, ClaimsPrincipal user, Listings listings, IMemberDirectory members, CancellationToken cancellationToken)
    {
        Task<bool> seesHiddenTask = SeesHiddenAsync(memberId, user, members, cancellationToken);
        Task<List<ListingDetails>> listingsTask = listings.FindByMemberAsync(memberId, cancellationToken);
        await Task.WhenAll(seesHiddenTask, listingsTask);

        bool seesHidden = await seesHiddenTask;
        return Results.Ok((await listingsTask)
            .Where(listing => !listing.IsHidden || seesHidden)
            .Select(listing => new ListingSummaryResponse(
                listing.Id, listing.Kind, listing.Title, listing.Area, listing.IsAvailable, listing.IsOnLoan, listing.UseBy < listings.Today,
                listing.PhotoIds[0])));
    }

    /// <summary>Whether someone sees a member's listings while a suspension hides them.</summary>
    private static async Task<bool> SeesHiddenAsync(
        Guid ownerId, ClaimsPrincipal user, IMemberDirectory members, CancellationToken cancellationToken) =>
        CoopMarketAuthPolicies.IsStaff(user) || (await members.FindAsync(user, cancellationToken))?.Id == ownerId;

    private static async Task<IResult> GetNearbyAsync(
        string? place, int radiusKm, ListingKind? kind, bool? availableOnly, int? page, Listings listings,
        IMemberDirectory members, IReputation reputation, IVerifications verifications, PlaceDirectory places,
        CancellationToken cancellationToken)
    {
        Area? centre = places.Find(place);
        var errors = new Dictionary<string, string[]>();
        if (centre is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        if (radiusKm is < 1 or > MaxRadiusKm)
            errors["radiusKm"] = [$"Choose a distance of 1 to {MaxRadiusKm} km."];
        if (kind is { } wanted && !Enum.IsDefined(wanted))
            errors["kind"] = ["Choose Item or Produce."];
        if (page is < 1 or > MaxPage)
            errors["page"] = [$"Choose a page from 1 to {MaxPage}."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        (IReadOnlyList<NearbyListing> found, bool hasMore) =
            await listings.FindNearbyAsync(centre!, radiusKm, kind, availableOnly == true, page ?? 1, cancellationToken);
        Guid[] owners = [.. found.Select(listing => listing.MemberId).Distinct()];
        Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> membersTask = LoadMembersAsync();
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync(owners, cancellationToken);
        await Task.WhenAll(membersTask, reviewsTask);

        (Dictionary<Guid, string> names, Dictionary<Guid, VerificationSummary> verified) = await membersTask;
        Dictionary<Guid, ReviewSummary> reviews = await reviewsTask;

        return Results.Ok(new NearbyResponse(
            centre!.Name,
            [
                .. found.Where(listing => names.ContainsKey(listing.MemberId)).Select(listing => new NearbyListingResponse(
                    listing.Id, listing.Kind, listing.Title, listing.Quantity, listing.UseBy, listing.Area, listing.DistanceKm,
                    listing.PhotoId, listing.IsOnLoan, names[listing.MemberId], reviews.GetValueOrDefault(listing.MemberId),
                    verified.GetValueOrDefault(listing.MemberId)))
            ],
            hasMore));

        async Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> LoadMembersAsync() =>
            (await members.FindNamesAsync(owners, cancellationToken), await verifications.FindAsync(owners, cancellationToken));
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, IReputation reputation,
        IVerifications verifications, CancellationToken cancellationToken)
    {
        Task<ListingDetails?> listingTask = listings.FindAsync(id, cancellationToken);
        Task<MemberSummary?> viewerTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(listingTask, viewerTask);

        if (await listingTask is not { } listing)
            return Results.NotFound();

        MemberSummary? viewer = await viewerTask;
        if (listing.IsHidden && !CoopMarketAuthPolicies.IsStaff(user) && viewer?.Id != listing.MemberId)
            return Results.NotFound();

        Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified)> ownerTask = LoadOwnerAsync();
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync([listing.MemberId], cancellationToken);
        await Task.WhenAll(ownerTask, reviewsTask);

        (MemberSummary? member, Dictionary<Guid, VerificationSummary> verified) = await ownerTask;
        if (member is null)
            return Results.NotFound();

        Dictionary<Guid, ReviewSummary> reviews = await reviewsTask;
        return Results.Ok(new ListingResponse(
            listing.Id, listing.Kind, listing.Title, listing.Description, listing.Quantity, listing.UseBy, listing.Area,
            listing.IsAvailable, listing.IsPromised, listing.IsOnLoan, listing.UseBy < listings.Today, listing.PublishedAtUtc,
            listing.PhotoIds, member.Id, member.DisplayName,
            viewer?.Id == member.Id, member.DistanceKmFrom(viewer),
            reviews.GetValueOrDefault(member.Id),
            verified.GetValueOrDefault(member.Id)));

        async Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified)> LoadOwnerAsync()
        {
            MemberSummary? found = viewer?.Id == listing.MemberId
                ? viewer
                : await members.FindAsync(listing.MemberId, cancellationToken);
            if (found is null)
                return (null, []);

            return (found, await verifications.FindAsync([found.Id], cancellationToken));
        }
    }

    private static async Task<IResult> GetPhotoAsync(
        Guid id, Guid photoId, ClaimsPrincipal user, Listings listings, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await listings.FindHiddenOwnerAsync(id, cancellationToken) is { } owner &&
            !await SeesHiddenAsync(owner, user, members, cancellationToken))
            return Results.NotFound();

        return await listings.FindPhotoAsync(id, photoId, cancellationToken) is { } photo
            ? Results.Bytes(photo, "image/jpeg")
            : Results.NotFound();
    }

    private static async Task<IResult> PublishAsync(
        Guid id, [AsParameters] ListingForm form, [FromForm] string? kind, ClaimsPrincipal user, Listings listings,
        IMemberDirectory members, PlaceDirectory places, PhotoCleaner cleaner, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid(); // uploading may take a while, so the suspension could be newer than the call
        if (!Enum.TryParse(kind ?? nameof(ListingKind.Item), ignoreCase: true, out ListingKind parsed) || !Enum.IsDefined(parsed))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Choose Item or Produce."] });

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, parsed, keptPhotos: 0, listings.Today, places, cleaner, cancellationToken);
        if (details is null)
            return Results.ValidationProblem(errors);

        await listings.PublishAsync(
            new Listing
            {
                Id = id,
                MemberId = memberId,
                Kind = parsed,
                Title = details.Title,
                Description = details.Description,
                Quantity = details.Quantity,
                UseBy = details.UseBy,
                Area = details.Area,
                PublishedAtUtc = clock.GetUtcNow(),
                Photos = [.. details.Photos.Select((content, index) => new ListingPhoto { Position = index, Content = content })]
            },
            cancellationToken);

        // An ID that was already taken by someone else must not look like success.
        return (await listings.FindAsync(id, cancellationToken))?.MemberId == memberId ? Results.NoContent() : Results.Conflict();
    }

    /// <summary>Replaces the details, removes the photos that aren't in <paramref name="keepPhotos" /> and adds the new ones.</summary>
    private static async Task<IResult> EditAsync(
        Guid id, [AsParameters] ListingForm form, [FromForm] Guid[]? keepPhotos, ClaimsPrincipal user, Listings listings,
        IOpenRequests requests, IMemberDirectory members, PlaceDirectory places, PhotoCleaner cleaner,
        CancellationToken cancellationToken)
    {
        Task<ListingDetails?> listingTask = listings.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(listingTask, memberTask);

        if (await listingTask is not { } listing)
            return Results.NotFound();
        if ((await memberTask)?.Id != listing.MemberId)
            return Results.Forbid();

        List<Guid> removed = [.. listing.PhotoIds.Except(keepPhotos ?? [])];
        (CheckedForm? details, Dictionary<string, string[]> errors) = await CheckAsync(
            form, listing.Kind, listing.PhotoIds.Count - removed.Count, listings.Today, places, cleaner, cancellationToken);
        if (details is null)
            return Results.ValidationProblem(errors);

        bool saved = await listings.EditAsync(
            id,
            edited =>
            {
                edited.Title = details.Title;
                edited.Description = details.Description;
                edited.Quantity = details.Quantity;
                edited.UseBy = details.UseBy;
                edited.Area = details.Area;
            },
            removed, details.Photos, await requests.FindSeekersAsync(id, cancellationToken), cancellationToken);
        return saved ? Results.NoContent() : Results.Conflict();
    }

    /// <summary>Checks what a member typed, and cleans the photos once everything else is right.</summary>
    private static async Task<(CheckedForm? Details, Dictionary<string, string[]> Errors)> CheckAsync(
        ListingForm form, ListingKind kind, int keptPhotos, DateOnly today, PlaceDirectory places, PhotoCleaner cleaner,
        CancellationToken cancellationToken)
    {
        string title = form.Title?.Trim() ?? "", description = form.Description?.Trim() ?? "";
        string? quantity = null;
        DateOnly? useBy = null;
        Area? area = places.Find(form.Place);
        var errors = new Dictionary<string, string[]>();
        if (title.Length is 0 or > Listing.TitleMaxLength)
            errors["title"] = [$"Enter a title of up to {Listing.TitleMaxLength} characters."];
        if (description.Length is 0 or > Listing.DescriptionMaxLength)
            errors["description"] = [$"Enter a description of up to {Listing.DescriptionMaxLength} characters."];
        if (area is null)
            errors["place"] = [PlacesEndpoints.Unknown];

        if (kind == ListingKind.Produce)
        {
            quantity = form.Quantity?.Trim() ?? "";
            if (quantity.Length is 0 or > Listing.QuantityMaxLength)
                errors["quantity"] = [$"Say how much there is, in up to {Listing.QuantityMaxLength} characters."];
            if (DateOnly.TryParseExact(form.UseBy, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date) &&
                date >= today && date <= today.AddYears(1))
                useBy = date;
            else
                errors["useBy"] = ["Choose a date from today to a year from now."];
        }

        if (keptPhotos + form.Photos.Count is 0 or > Listing.MaxPhotos)
            errors["photos"] = [$"Have 1 to {Listing.MaxPhotos} photos."];
        else if (form.Photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors["photos"] = [$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."];
        if (errors.Count > 0)
            return (null, errors);

        if (await cleaner.CleanAsync(form.Photos, cancellationToken) is not { } photos)
        {
            errors["photos"] = [PhotoCleaner.NotAPhoto];
            return (null, errors);
        }

        return (new CheckedForm(title, description, quantity, useBy, area!, photos), errors);
    }

    private static Task<IResult> SetAvailabilityAsync(
        Guid id, SetAvailabilityRequest request, ClaimsPrincipal user, Listings listings, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ChangeOwnAsync(
            id, user, listings, members,
            _ => listings.SetAvailabilityAsync(id, request.IsAvailable, cancellationToken),
            cancellationToken);

    /// <summary>Deletes a listing, unless its owner has promised it to someone. They have to cancel that first.</summary>
    private static Task<IResult> DeleteAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IOpenRequests requests, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ChangeOwnAsync(
            id, user, listings, members,
            async listing =>
            {
                if (listing.IsPromised)
                    return false;

                await requests.CloseForListingAsync(id, cancellationToken);
                return await listings.DeleteAsync(id, cancellationToken);
            },
            cancellationToken);

    private static async Task<IResult> ChangeOwnAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, Func<ListingDetails, Task<bool>> change,
        CancellationToken cancellationToken)
    {
        Task<ListingDetails?> listingTask = listings.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(listingTask, memberTask);

        if (await listingTask is not { } listing)
            return Results.NotFound();
        if ((await memberTask)?.Id != listing.MemberId)
            return Results.Forbid();

        return await change(listing) ? Results.NoContent() : Results.Conflict();
    }
}

internal sealed record SetAvailabilityRequest(bool IsAvailable);

/// <summary>What a member types about a listing, whether it is new or not.</summary>
internal sealed record ListingForm(
    [FromForm] string? Title, [FromForm] string? Description, [FromForm] string? Quantity, [FromForm] string? UseBy,
    [FromForm] string? Place, IFormFileCollection Photos);

internal sealed record CheckedForm(
    string Title, string Description, string? Quantity, DateOnly? UseBy, Area Area, IReadOnlyList<byte[]> Photos);

internal sealed record ListingSummaryResponse(
    Guid Id, ListingKind Kind, string Title, string Area, bool IsAvailable, bool IsOnLoan, bool HasExpired, Guid PhotoId);

internal sealed record NearbyListingResponse(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid PhotoId,
    bool IsOnLoan, string MemberName, ReviewSummary? Reviews, VerificationSummary? Verification);

internal sealed record NearbyResponse(string Place, IReadOnlyList<NearbyListingResponse> Listings, bool HasMore);

/// <param name="IsPromised">Whether two members agreed on it, so that nobody else can ask for it.</param>
/// <param name="IsOnLoan">Whether it also changed hands.</param>
/// <param name="DistanceKm">Roughly how far its owner is from whoever asked, or null when that isn't known.</param>
/// <param name="Reviews">How its owner was reviewed, or null when nobody has.</param>
/// <param name="Verification">What was checked about its owner, or null.</param>
internal sealed record ListingResponse(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool IsPromised, bool IsOnLoan, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds,
    Guid MemberId, string MemberName, bool IsYours, int? DistanceKm, ReviewSummary? Reviews,
    VerificationSummary? Verification);
