using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Photos;
using CoopMarket.Api.Places;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace CoopMarket.Api.Modules.Sharing;

internal static class SharingEndpoints
{
    /// <summary>Reaches from any place on the island to any other.</summary>
    internal const int MaxRadiusKm = 500;

    private static readonly long MaxRequestBytes = PhotoUploadValidation.MaxRequestBytes(Listing.MaxPhotos);
    // A photo never changes, but it can be removed or hidden, so shared caches must not keep it.
    private const string PhotoCacheControl = "private, max-age=86400";

    public static void MapSharingEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder listings = app.MapGroup("/api/v1/listings")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(SharingModule.Name);

        listings.MapGet("/", GetByMemberAsync);
        listings.MapGet("/interests", GetInterestsAsync);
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
        listings.MapPut("/{id:guid}/interest", RegisterInterestAsync);
        listings.MapDelete("/{id:guid}/interest", WithdrawInterestAsync).AllowWhileSuspended();
        listings.MapDelete("/{id:guid}", DeleteAsync).AllowWhileSuspended();
    }

    private static async Task<IResult> GetInterestsAsync(
        ClaimsPrincipal user, Listings listings, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } viewer)
            return Results.Ok(Array.Empty<ListingInterestResponse>());

        List<ListingInterestSummary> found = await listings.FindInterestsByMemberAsync(viewer.Id, cancellationToken);
        return Results.Ok(found.Select(ListingInterestResponse.From).ToArray());
    }

    private static async Task<IResult> RegisterInterestAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, IBlocks blocks,
        CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        ListingDetails? listing = await listings.FindAsync(id, cancellationToken);
        if (listing is null || listing.IsHidden)
            return Results.NotFound();

        if (listing.MemberId != memberId && await blocks.AreBlockedAsync(memberId, listing.MemberId, cancellationToken))
            return Results.Conflict();

        return await listings.RegisterInterestAsync(id, memberId, cancellationToken)
            ? Results.NoContent()
            : Results.Conflict();
    }

    private static async Task<IResult> WithdrawInterestAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } viewer)
            return Results.Forbid();

        await listings.WithdrawInterestAsync(id, viewer.Id, cancellationToken);
        return Results.NoContent();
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
        return Results.Ok(MemberListingsResponse.From(found, hasMore, isBlocked, listings.Today));
    }

    /// <returns>Everyone with whom a signed-in member can't start anything.</returns>
    private static async Task<IReadOnlyCollection<Guid>> FindBlockedAsync(
        ClaimsPrincipal user, IBlocks blocks, CancellationToken cancellationToken) =>
        user.TryGetAccountId(out string? accountId) ? await blocks.FindForAccountAsync(accountId, cancellationToken) : [];

    /// <summary>Whether someone sees a member's listings while a suspension hides them.</summary>
    private static async Task<bool> SeesHiddenAsync(
        Guid ownerId, ClaimsPrincipal user, IMemberDirectory members, CancellationToken cancellationToken) =>
        CoopMarketAuthPolicies.IsStaff(user) || (await members.FindAsync(user, cancellationToken))?.Id == ownerId;

    private static async Task<IResult> GetNearbyAsync(
        [AsParameters] NearbyListingsQuery query, ClaimsPrincipal user, Listings listings, IMemberDirectory members,
        IBlocks blocks, IReputation reputation, IVerifications verifications, PlaceDirectory places,
        CancellationToken cancellationToken)
    {
        (Area? centre, Dictionary<string, string[]> errors) = ListingFormValidator.CheckNearby(query, places);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        IReadOnlyCollection<Guid> blocked = await FindBlockedAsync(user, blocks, cancellationToken);
        (IReadOnlyList<NearbyListing> found, bool hasMore) = await listings.FindNearbyAsync(
            new NearbySearchQuery(centre!, query.RadiusKm, query.Kind, query.AvailableOnly == true, blocked, query.Page ?? 1),
            cancellationToken);

        Guid[] owners = [.. found.Select(listing => listing.MemberId).Distinct()];
        Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> membersTask =
            LoadNearbyOwnersAsync(owners, members, verifications, cancellationToken);
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync(owners, cancellationToken);
        await Task.WhenAll(membersTask, reviewsTask);

        (Dictionary<Guid, string> names, Dictionary<Guid, VerificationSummary> verified) = await membersTask;
        return Results.Ok(NearbyResponse.From(centre!.Name, found, hasMore, names, await reviewsTask, verified));
    }

    private static async Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> LoadNearbyOwnersAsync(
        Guid[] owners, IMemberDirectory members, IVerifications verifications, CancellationToken cancellationToken) =>
        (await members.FindNamesAsync(owners, cancellationToken), await verifications.FindAsync(owners, cancellationToken));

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
        if (!CanView(listing, user, viewer))
            return Results.NotFound();

        Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified, int VouchCount)> ownerTask =
            LoadOwnerAsync(listing.MemberId, viewer, members, verifications, vouches, cancellationToken);
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync([listing.MemberId], cancellationToken);
        await Task.WhenAll(ownerTask, reviewsTask);

        (MemberSummary? member, Dictionary<Guid, VerificationSummary> verified, int vouchCount) = await ownerTask;
        if (member is null)
            return Results.NotFound();

        // Like a listing that its owner can't offer at the moment, so that nobody learns who blocked them.
        bool isBlocked = viewer is not null && viewer.Id != member.Id &&
                         await blocks.AreBlockedAsync(viewer.Id, member.Id, cancellationToken);
        bool hasRegisteredInterest = viewer is not null && viewer.Id != member.Id && listing.IsOnLoan &&
                                     await listings.HasInterestAsync(listing.Id, viewer.Id, cancellationToken);
        return Results.Ok(ListingResponse.From(
            listing, member, viewer, listings.Today, isBlocked, await reviewsTask, verified, vouchCount,
            hasRegisteredInterest));
    }

    private static bool CanView(ListingDetails listing, ClaimsPrincipal user, MemberSummary? viewer) =>
        !listing.IsHidden || CoopMarketAuthPolicies.IsStaff(user) || viewer?.Id == listing.MemberId;

    private static async Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified, int VouchCount)> LoadOwnerAsync(
        Guid ownerId, MemberSummary? viewer, IMemberDirectory members, IVerifications verifications, IVouches vouches,
        CancellationToken cancellationToken)
    {
        MemberSummary? found = viewer?.Id == ownerId ? viewer : await members.FindAsync(ownerId, cancellationToken);
        return found is null
            ? (null, [], 0)
            : (found, await verifications.FindAsync([found.Id], cancellationToken), await vouches.CountAsync(found.Id, cancellationToken));
    }

    private static async Task<IResult> GetPhotoAsync(
        Guid id, Guid photoId, ClaimsPrincipal user, Listings listings, IMemberDirectory members, HttpContext context,
        CancellationToken cancellationToken)
    {
        var etag = new EntityTagHeaderValue($"\"{photoId:N}\"");
        bool unchanged = MatchesIfNoneMatch(context.Request, etag);
        var found = await listings.FindPhotoAsync(id, photoId, unchanged, cancellationToken);
        if (found is null || found.HiddenOwner is { } owner && !await SeesHiddenAsync(owner, user, members, cancellationToken))
            return Results.NotFound();

        context.Response.Headers.CacheControl = found.HiddenOwner is null ? PhotoCacheControl : "no-store";
        if (unchanged)
        {
            context.Response.Headers.ETag = etag.ToString();
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        byte[] photo = found.Content!;
        return Results.Bytes(photo, "image/jpeg", entityTag: etag);
    }

    private static bool MatchesIfNoneMatch(HttpRequest request, EntityTagHeaderValue etag) =>
        request.GetTypedHeaders().IfNoneMatch.Any(
            tag => tag.Equals(EntityTagHeaderValue.Any) || etag.Compare(tag, useStrongComparison: false));

    private static async Task<IResult> PublishAsync(
        Guid id, [AsParameters] ListingForm form, [FromForm] string? kind, ClaimsPrincipal user, Listings listings,
        IMemberDirectory members, PlaceDirectory places, PhotoCleaner cleaner, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid(); // uploading may take a while, so the suspension could be newer than the call
        if (!Enum.TryParse(kind ?? nameof(ListingKind.Item), ignoreCase: true, out ListingKind parsed) || !Enum.IsDefined(parsed))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = [ListingFormValidator.InvalidKind] });

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await ListingFormValidator.CheckAsync(form, parsed, keptPhotos: 0, listings.Today, places, cleaner, cancellationToken);
        if (details is null)
            return Results.ValidationProblem(errors);

        await listings.PublishAsync(details.ToListing(id, memberId, parsed, clock.GetUtcNow()), cancellationToken);
        // An ID that was already taken by someone else must not look like success.
        return ApiResults.NoContentOrConflict((await listings.FindAsync(id, cancellationToken))?.MemberId == memberId);
    }

    /// <summary>Replaces the details, removes the photos that aren't in <paramref name="keepPhotos" /> and adds the new ones.</summary>
    private static Task<IResult> EditAsync(
        Guid id, [AsParameters] ListingForm form, [FromForm] Guid[]? keepPhotos, ClaimsPrincipal user, Listings listings,
        IOpenRequests requests, IMemberDirectory members, PlaceDirectory places, PhotoCleaner cleaner,
        CancellationToken cancellationToken) =>
        WithOwnListingAsync(id, user, listings, members, async listing =>
        {
            List<Guid> removed = [.. listing.PhotoIds.Except(keepPhotos ?? [])];
            (CheckedForm? details, Dictionary<string, string[]> errors) = await ListingFormValidator.CheckAsync(
                form, listing.Kind, listing.PhotoIds.Count - removed.Count, listings.Today, places, cleaner, cancellationToken);
            if (details is null)
                return Results.ValidationProblem(errors);

            bool saved = await listings.EditAsync(
                id, details.ApplyTo, removed, details.Photos,
                await requests.FindSeekersAsync(id, cancellationToken), cancellationToken);
            return saved ? Results.NoContent() : Results.Conflict();
        }, cancellationToken);

    private static Task<IResult> SetAvailabilityAsync(
        Guid id, SetAvailabilityRequest request, ClaimsPrincipal user, Listings listings, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ChangeOwnAsync(id, user, listings, members, _ => listings.SetAvailabilityAsync(id, request.IsAvailable, cancellationToken), cancellationToken);

    /// <summary>Deletes a listing, unless its owner has promised it to someone. They have to cancel that first.</summary>
    private static Task<IResult> DeleteAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IOpenRequests requests, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        ChangeOwnAsync(id, user, listings, members, async listing =>
        {
            if (listing.IsPromised)
                return false;

            await requests.CloseForListingAsync(id, cancellationToken);
            return await listings.DeleteAsync(id, cancellationToken);
        }, cancellationToken);

    private static Task<IResult> ChangeOwnAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, Func<ListingDetails, Task<bool>> change,
        CancellationToken cancellationToken) =>
        WithOwnListingAsync(id, user, listings, members, async listing => await change(listing) ? Results.NoContent() : Results.Conflict(), cancellationToken);

    private static async Task<IResult> WithOwnListingAsync(
        Guid id, ClaimsPrincipal user, Listings listings, IMemberDirectory members, Func<ListingDetails, Task<IResult>> action,
        CancellationToken cancellationToken)
    {
        Task<ListingDetails?> listingTask = listings.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(listingTask, memberTask);

        if (await listingTask is not { } listing)
            return Results.NotFound();
        return (await memberTask)?.Id == listing.MemberId ? await action(listing) : Results.Forbid();
    }
}
