using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Exchanges;

internal static class ExchangesEndpoints
{
    public static void MapExchangesEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder requests = app.MapGroup("/api/v1/requests")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(ExchangesModule.Name);

        requests.MapGet("/", GetCurrentAsync);
        requests.MapGet("/{id:guid}", GetAsync);
        requests.MapPut("/{id:guid}", SendAsync);
        requests.MapPut("/{id:guid}/answer", AnswerAsync);
        requests.MapPost("/{id:guid}/extension", ExtendAsync);
    }

    private static async Task<IResult> GetCurrentAsync(
        Guid? listingId, ClaimsPrincipal user, Requests requests, IMemberDirectory members, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        // Someone who has just joined may have no profile yet, and so no requests.
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Ok(Array.Empty<RequestSummaryResponse>());

        List<ListingRequest> found = await requests.FindCurrentAsync(member.Id, listingId, cancellationToken);
        Dictionary<Guid, string> names = await members.FindNamesAsync(
            [.. found.Select(request => request.OtherMember(member.Id)).Distinct()], cancellationToken);
        DateOnly today = Ireland.Today(clock);
        return Results.Ok(found.Select(request => new RequestSummaryResponse(
            request.Id, request.ListingId, request.ListingTitle, request.Status, request.Exchange?.Status, request.SeekerId == member.Id,
            names.GetValueOrDefault(request.OtherMember(member.Id)), request.Exchange?.DueOn,
            request.Exchange?.IsOverdue(today) == true, request.Exchange?.OpenClaimId is not null)));
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Requests requests, IReputation reputation, IVerifications verifications,
        IVouches vouches, IMemberDirectory members, TimeProvider clock, CancellationToken cancellationToken)
    {
        Task<ListingRequest?> requestTask = requests.FindAsync(id, cancellationToken);
        Task<MemberSummary?> viewerTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(requestTask, viewerTask);

        if (await requestTask is not { } request)
            return Results.NotFound();
        MemberSummary? viewer = await viewerTask;
        if (viewer is null || !request.IsParty(viewer.Id))
            return Results.Forbid();

        Guid otherId = request.OtherMember(viewer.Id);
        Task<(MemberSummary? Other, Dictionary<Guid, VerificationSummary> Verified, int VouchCount)> otherTask = LoadOtherAsync();
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync([otherId], cancellationToken);
        await Task.WhenAll(otherTask, reviewsTask);

        (MemberSummary? other, Dictionary<Guid, VerificationSummary> verified, int vouchCount) = await otherTask;
        ReviewSummary? reviews = (await reviewsTask).GetValueOrDefault(otherId);
        RequestStatus status = request.StatusAt(clock.GetUtcNow());
        return Results.Ok(new RequestResponse(
            request.Id, request.ListingId, request.ListingKind, request.ListingTitle, request.Purpose, request.Timing, status,
            request.CreatedAtUtc, request.ExpiresAtUtc, request.SeekerId == viewer.Id,
            status == RequestStatus.Open && request.RemindAtUtc is null, other is { IsSuspended: false } ? otherId : null, other?.DisplayName, other?.DistanceKmFrom(viewer),
            other is null ? null : reviews,
            verified.GetValueOrDefault(otherId), vouchCount));

        async Task<(MemberSummary? Other, Dictionary<Guid, VerificationSummary> Verified, int VouchCount)> LoadOtherAsync() =>
            (await members.FindAsync(otherId, cancellationToken), await verifications.FindAsync([otherId], cancellationToken),
                await vouches.CountAsync(otherId, cancellationToken));
    }

    private static async Task<IResult> SendAsync(
        Guid id, SendRequest form, ClaimsPrincipal user, Requests requests, Loans loans, IListingDirectory listings, IMemberDirectory members,
        IBlocks blocks, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } member)
            return Results.Forbid();

        (CheckedSendRequest? details, Dictionary<string, string[]> errors) = CheckSendRequest(form);
        if (details is null)
            return Results.ValidationProblem(errors);

        if (await listings.FindAsync(form.ListingId, cancellationToken) is not { } listing)
            return Results.NotFound();
        if (listing.MemberId == member.Id)
            return Results.Forbid();
        // The same answer as for something that is no longer available, so that nobody learns who blocked them.
        if ((await blocks.FindForAsync(member.Id, cancellationToken)).Contains(listing.MemberId))
            listing = listing with { CanBeAskedFor = false };

        return Answer(await SendOrConfirmExistingAsync(id, listing, member.Id, details, requests, loans, clock, cancellationToken));
    }

    private static (CheckedSendRequest? Details, Dictionary<string, string[]> Errors) CheckSendRequest(SendRequest form)
    {
        string purpose = form.Purpose?.Trim() ?? "", timing = form.Timing?.Trim() ?? "";
        int daysOpen = form.DaysOpen ?? ListingRequest.DefaultDaysOpen;
        var errors = new Dictionary<string, string[]>();
        if (purpose.Length is 0 or > ListingRequest.PurposeMaxLength)
            errors["purpose"] = [$"Say what you would like it for, in up to {ListingRequest.PurposeMaxLength} characters."];
        if (timing.Length is 0 or > ListingRequest.TimingMaxLength)
            errors["timing"] = [$"Say when would suit you, in up to {ListingRequest.TimingMaxLength} characters."];
        if (daysOpen is < 1 or > ListingRequest.MaxDaysOpen)
            errors["daysOpen"] = [$"Choose 1 to {ListingRequest.MaxDaysOpen} days."];
        return (errors.Count == 0 ? new CheckedSendRequest(purpose, timing, daysOpen) : null, errors);
    }

    private static async Task<bool> SendOrConfirmExistingAsync(
        Guid id, ListingOffer listing, Guid seekerId, CheckedSendRequest details, Requests requests, Loans loans,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        // A repeat of a request that was already sent still succeeds when that is no longer possible.
        if (!listing.CanBeAskedFor || await loans.HasOverdueAsync(seekerId, cancellationToken))
            return (await requests.FindAsync(id, cancellationToken))?.SeekerId == seekerId;

        return await requests.SendAsync(CreateListingRequest(id, listing, seekerId, details, clock.GetUtcNow()), cancellationToken);
    }

    private static ListingRequest CreateListingRequest(
        Guid id, ListingOffer listing, Guid seekerId, CheckedSendRequest details, DateTimeOffset now)
    {
        DateTimeOffset expires = now.AddDays(details.DaysOpen);
        return new ListingRequest
        {
            Id = id,
            ListingId = listing.Id,
            ListingKind = listing.Kind,
            ListingTitle = listing.Title,
            SharerId = listing.MemberId,
            SeekerId = seekerId,
            Purpose = details.Purpose,
            Timing = details.Timing,
            CreatedAtUtc = now,
            ExpiresAtUtc = expires,
            RemindAtUtc = ListingRequest.ReminderFor(now, expires)
        };
    }

    private static IResult Answer(bool isDone) => isDone ? Results.NoContent() : Results.Conflict();

    /// <summary>Says yes or no. Only the listing's owner may.</summary>
    private static async Task<IResult> AnswerAsync(
        Guid id, AnswerRequest answer, ClaimsPrincipal user, Requests requests, IMemberDirectory members,
        CancellationToken cancellationToken) =>
        await ChangeAsync(
            id, request => request.SharerId, user, requests, members,
            () => requests.AnswerAsync(id, answer.Accept, cancellationToken), cancellationToken);

    /// <summary>Keeps a request open for another week. Only the member who made it may, once they were reminded.</summary>
    private static async Task<IResult> ExtendAsync(
        Guid id, ClaimsPrincipal user, Requests requests, IMemberDirectory members, CancellationToken cancellationToken) =>
        await ChangeAsync(
            id, request => request.SeekerId, user, requests, members,
            () => requests.ExtendAsync(id, cancellationToken), cancellationToken);

    private static async Task<IResult> ChangeAsync(
        Guid id, Func<ListingRequest, Guid> whoMay, ClaimsPrincipal user, Requests requests, IMemberDirectory members,
        Func<Task<bool>> change, CancellationToken cancellationToken)
    {
        Task<ListingRequest?> requestTask = requests.FindAsync(id, cancellationToken);
        Task<MemberSummary?> memberTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(requestTask, memberTask);

        if (await requestTask is not { } request)
            return Results.NotFound();
        if ((await memberTask)?.Id != whoMay(request))
            return Results.Forbid();

        return await change() ? Results.NoContent() : Results.Conflict();
    }
}

/// <param name="ListingId">What to ask for.</param>
/// <param name="Purpose">What the member would like it for.</param>
/// <param name="Timing">When it would suit them.</param>
/// <param name="DaysOpen">How long to wait for an answer, or null for a week.</param>
internal sealed record SendRequest(Guid ListingId, string? Purpose, string? Timing, int? DaysOpen);

internal sealed record CheckedSendRequest(string Purpose, string Timing, int DaysOpen);

internal sealed record AnswerRequest(bool Accept);

/// <param name="Id">The request.</param>
/// <param name="ListingId">What was asked for.</param>
/// <param name="ListingTitle">Its title at the time.</param>
/// <param name="Status">Open or accepted.</param>
/// <param name="ExchangeStatus">How far the two members have come, once accepted.</param>
/// <param name="IsYours">Whether whoever asks made the request. Otherwise they received it.</param>
/// <param name="MemberName">The other member, or null when they left.</param>
/// <param name="DueOn">The last day of the loan, once it changed hands.</param>
/// <param name="IsOverdue">Whether that day has passed.</param>
/// <param name="HasOpenClaim">Whether a claim about the loan isn't settled yet.</param>
internal sealed record RequestSummaryResponse(
    Guid Id, Guid ListingId, string ListingTitle, RequestStatus Status, ExchangeStatus? ExchangeStatus, bool IsYours,
    string? MemberName, DateOnly? DueOn, bool IsOverdue, bool HasOpenClaim);

/// <param name="Id">The request.</param>
/// <param name="ListingId">What was asked for.</param>
/// <param name="ListingKind">Whether it is lent or given away.</param>
/// <param name="ListingTitle">Its title at the time.</param>
/// <param name="Purpose">What the seeker would like it for.</param>
/// <param name="Timing">When it would suit them.</param>
/// <param name="Status">How it stands now.</param>
/// <param name="CreatedAtUtc">When it was sent.</param>
/// <param name="ExpiresAtUtc">When it closes without an answer.</param>
/// <param name="IsYours">Whether whoever asks made the request. Otherwise they received it.</param>
/// <param name="CanExtend">Whether it is about to expire, so that the seeker may keep it open.</param>
/// <param name="MemberId">The other member, or null when their profile can't be seen.</param>
/// <param name="MemberName">The other member's name, or null when they left.</param>
/// <param name="DistanceKm">Roughly how far away they are, or null when that isn't known.</param>
/// <param name="Reviews">How the other member was reviewed, or null when nobody has.</param>
/// <param name="Verification">What was checked about the other member, or null.</param>
/// <param name="VouchCount">How many members vouch for the other member.</param>
internal sealed record RequestResponse(
    Guid Id, Guid ListingId, ListingKind ListingKind, string ListingTitle, string Purpose, string Timing, RequestStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc, bool IsYours, bool CanExtend, Guid? MemberId, string? MemberName,
    int? DistanceKm, ReviewSummary? Reviews, VerificationSummary? Verification, int VouchCount);
