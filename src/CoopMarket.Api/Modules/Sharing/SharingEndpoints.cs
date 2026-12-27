using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Photos;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace CoopMarket.Api.Modules.Sharing;

internal static class SharingEndpoints
{
    /// <summary>Reaches from any place on the island to any other.</summary>
    internal const int MaxRadiusKm = 500;

    private const long MaxRequestBytes = (Listing.MaxPhotos * (long)PhotoCleaner.MaxUploadBytes) + (1024 * 1024);
    // A photo never changes, but it can be removed or hidden, so shared caches must not keep it.
    private const string PhotoCacheControl = "private, max-age=86400";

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
        Guid memberId, int? page, ClaimsPrincipal user, Listings listings, IMemberDirectory members, IBlocks blocks,
        CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        MemberSummary? viewer = await members.FindAsync(user, cancellationToken);
        bool seesHidden = CoopMarketAuthPolicies.IsStaff(user) || viewer?.Id == memberId;
        Task<(IReadOnlyList<ListingSummary> Listings, bool HasMore)> listingsTask =
            listings.FindByMemberAsync(memberId, page ?? 1, seesHidden, cancellationToken);
        Task<bool> blockedTask = viewer is not null && viewer.Id != memberId
            ? blocks.AreBlockedAsync(viewer.Id, memberId, cancellationToken)
            : Task.FromResult(false);
        await Task.WhenAll(listingsTask, blockedTask);

        (IReadOnlyList<ListingSummary> found, bool hasMore) = await listingsTask;
        bool isBlocked = await blockedTask;
        return Results.Ok(new MemberListingsResponse(
            [
                .. found.Select(listing => new ListingSummaryResponse(
                    listing.Id, listing.Kind, listing.Title, listing.Area, listing.IsAvailable && !isBlocked, listing.IsOnLoan,
                    listing.UseBy < listings.Today, listing.PhotoId))
            ],
            hasMore));
    }

    /// <returns>Everyone with whom a signed-in member can't start anything.</returns>
    private static async Task<IReadOnlyCollection<Guid>> FindBlockedAsync(
        ClaimsPrincipal user, IBlocks blocks, CancellationToken cancellationToken) =>
        user.FindFirstValue("sub") is { Length: > 0 } accountId ? await blocks.FindForAccountAsync(accountId, cancellationToken) : [];

    /// <summary>Whether someone sees a member's listings while a suspension hides them.</summary>
    private static async Task<bool> SeesHiddenAsync(
        Guid ownerId, ClaimsPrincipal user, IMemberDirectory members, CancellationToken cancellationToken) =>
        CoopMarketAuthPolicies.IsStaff(user) || (await members.FindAsync(user, cancellationToken))?.Id == ownerId;

    private static async Task<IResult> GetNearbyAsync(
        string? place, int radiusKm, ListingKind? kind, bool? availableOnly, int? page, ClaimsPrincipal user, Listings listings,
        IMemberDirectory members, IBlocks blocks, IReputation reputation, IVerifications verifications, PlaceDirectory places,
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
        PageNumberValidation.AddErrorIfInvalid(page, errors);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        (IReadOnlyList<NearbyListing> found, bool hasMore) =
            await listings.FindNearbyAsync(centre!, radiusKm, kind, availableOnly == true,
                await FindBlockedAsync(user, blocks, cancellationToken), page ?? 1, cancellationToken);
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
        IVerifications verifications, IVouches vouches, IBlocks blocks, CancellationToken cancellationToken)
    {
        Task<ListingDetails?> listingTask = listings.FindAsync(id, cancellationToken);
        Task<MemberSummary?> viewerTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(listingTask, viewerTask);

        if (await listingTask is not { } listing)
            return Results.NotFound();

        MemberSummary? viewer = await viewerTask;
        if (listing.IsHidden && !CoopMarketAuthPolicies.IsStaff(user) && viewer?.Id != listing.MemberId)
            return Results.NotFound();

        Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified, int VouchCount, bool IsBlocked)> ownerTask = LoadOwnerAsync();
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync([listing.MemberId], cancellationToken);
        await Task.WhenAll(ownerTask, reviewsTask);

        (MemberSummary? member, Dictionary<Guid, VerificationSummary> verified, int vouchCount, bool isBlocked) = await ownerTask;
        if (member is null)
            return Results.NotFound();

        Dictionary<Guid, ReviewSummary> reviews = await reviewsTask;
        // Like a listing that its owner can't offer at the moment, so that nobody learns who blocked them.
        return Results.Ok(new ListingResponse(
            listing.Id, listing.Kind, listing.Title, listing.Description, listing.Quantity, listing.UseBy, listing.Area,
            listing.IsAvailable && !isBlocked, listing.IsPromised, listing.IsOnLoan, listing.UseBy < listings.Today, listing.PublishedAtUtc,
            listing.PhotoIds, member.Id, member.DisplayName,
            viewer?.Id == member.Id, member.DistanceKmFrom(viewer),
            reviews.GetValueOrDefault(member.Id),
            verified.GetValueOrDefault(member.Id), vouchCount));

        async Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified, int VouchCount, bool IsBlocked)> LoadOwnerAsync()
        {
            MemberSummary? found = viewer?.Id == listing.MemberId
                ? viewer
                : await members.FindAsync(listing.MemberId, cancellationToken);
            if (found is null)
                return (null, [], 0, false);

            Dictionary<Guid, VerificationSummary> ownerVerified = await verifications.FindAsync([found.Id], cancellationToken);
            int ownerVouches = await vouches.CountAsync(found.Id, cancellationToken);
            bool blocked = viewer is not null && viewer.Id != found.Id &&
                           await blocks.AreBlockedAsync(viewer.Id, found.Id, cancellationToken);
            return (found, ownerVerified, ownerVouches, blocked);
        }
    }

    private static async Task<IResult> GetPhotoAsync(
        Guid id, Guid photoId, ClaimsPrincipal user, Listings listings, IMemberDirectory members, HttpContext context,
        CancellationToken cancellationToken)
    {
        Guid? hiddenOwner = await listings.FindHiddenOwnerAsync(id, cancellationToken);
        if (hiddenOwner is { } owner && !await SeesHiddenAsync(owner, user, members, cancellationToken))
            return Results.NotFound();

        string cacheControl = hiddenOwner is null ? PhotoCacheControl : "no-store";
        var etag = new EntityTagHeaderValue($"\"{photoId:N}\"");
        IList<EntityTagHeaderValue> ifNoneMatch = context.Request.GetTypedHeaders().IfNoneMatch;
        if (ifNoneMatch.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || etag.Compare(tag, useStrongComparison: false)))
        {
            if (!await listings.PhotoExistsAsync(id, photoId, cancellationToken))
                return Results.NotFound();

            context.Response.Headers.CacheControl = cacheControl;
            context.Response.Headers.ETag = etag.ToString();
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        if (await listings.FindPhotoAsync(id, photoId, cancellationToken) is not { } photo)
            return Results.NotFound();

        context.Response.Headers.CacheControl = cacheControl;
        return Results.Bytes(photo, "image/jpeg", entityTag: etag);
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
        var errors = new Dictionary<string, string[]>();
        (string title, string description, Area? area) = CheckCoreFields(form, places, errors);
        (string? quantity, DateOnly? useBy) = kind == ListingKind.Produce
            ? CheckProduceFields(form, today, errors)
            : (null, null);
        CheckPhotos(form.Photos, keptPhotos, errors);
        if (errors.Count > 0)
            return (null, errors);

        IReadOnlyList<byte[]>? photos = await CleanPhotosAsync(form.Photos, cleaner, errors, cancellationToken);
        return photos is null
            ? (null, errors)
            : (new CheckedForm(title, description, quantity, useBy, area!, photos), errors);
    }

    private static (string Title, string Description, Area? Area) CheckCoreFields(
        ListingForm form, PlaceDirectory places, Dictionary<string, string[]> errors)
    {
        string title = form.Title?.Trim() ?? "", description = form.Description?.Trim() ?? "";
        Area? area = places.Find(form.Place);
        if (title.Length is 0 or > Listing.TitleMaxLength)
            errors["title"] = [$"Enter a title of up to {Listing.TitleMaxLength} characters."];
        if (description.Length is 0 or > Listing.DescriptionMaxLength)
            errors["description"] = [$"Enter a description of up to {Listing.DescriptionMaxLength} characters."];
        if (area is null)
            errors["place"] = [PlacesEndpoints.Unknown];
        return (title, description, area);
    }

    private static (string Quantity, DateOnly? UseBy) CheckProduceFields(
        ListingForm form, DateOnly today, Dictionary<string, string[]> errors)
    {
        string quantity = form.Quantity?.Trim() ?? "";
        if (quantity.Length is 0 or > Listing.QuantityMaxLength)
            errors["quantity"] = [$"Say how much there is, in up to {Listing.QuantityMaxLength} characters."];

        if (DateRangeParser.TryParseWithinOneYear(form.UseBy, today, out DateOnly useBy))
            return (quantity, useBy);

        errors["useBy"] = [DateRangeParser.WithinOneYearError];
        return (quantity, null);
    }

    private static void CheckPhotos(IFormFileCollection photos, int keptPhotos, Dictionary<string, string[]> errors)
    {
        if (keptPhotos + photos.Count is 0 or > Listing.MaxPhotos)
            errors["photos"] = [$"Have 1 to {Listing.MaxPhotos} photos."];
        else if (photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors["photos"] = [$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."];
    }

    private static async Task<IReadOnlyList<byte[]>?> CleanPhotosAsync(
        IFormFileCollection photos, PhotoCleaner cleaner, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (await cleaner.CleanAsync(photos, cancellationToken) is { } cleaned)
            return cleaned;

        errors["photos"] = [PhotoCleaner.NotAPhoto];
        return null;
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

internal sealed record MemberListingsResponse(IReadOnlyList<ListingSummaryResponse> Listings, bool HasMore);

internal sealed record NearbyListingResponse(
    Guid Id, ListingKind Kind, string Title, string? Quantity, DateOnly? UseBy, string Area, int DistanceKm, Guid PhotoId,
    bool IsOnLoan, string MemberName, ReviewSummary? Reviews, VerificationSummary? Verification);

internal sealed record NearbyResponse(string Place, IReadOnlyList<NearbyListingResponse> Listings, bool HasMore);

/// <param name="IsPromised">Whether two members agreed on it, so that nobody else can ask for it.</param>
/// <param name="IsOnLoan">Whether it also changed hands.</param>
/// <param name="DistanceKm">Roughly how far its owner is from whoever asked, or null when that isn't known.</param>
/// <param name="Reviews">How its owner was reviewed, or null when nobody has.</param>
/// <param name="Verification">What was checked about its owner, or null.</param>
/// <param name="VouchCount">How many members vouch for its owner.</param>
internal sealed record ListingResponse(
    Guid Id, ListingKind Kind, string Title, string Description, string? Quantity, DateOnly? UseBy, string Area,
    bool IsAvailable, bool IsPromised, bool IsOnLoan, bool HasExpired, DateTimeOffset PublishedAtUtc, IReadOnlyList<Guid> PhotoIds,
    Guid MemberId, string MemberName, bool IsYours, int? DistanceKm, ReviewSummary? Reviews,
    VerificationSummary? Verification, int VouchCount);
