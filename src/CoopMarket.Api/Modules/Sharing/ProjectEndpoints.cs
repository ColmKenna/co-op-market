using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Sharing;

internal static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder projects = app.MapGroup("/api/v1/projects")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .WithTags(SharingModule.Name);

        projects.MapGet("/", GetByMemberAsync);
        projects.MapGet("/mine", GetMineAsync);
        projects.MapGet("/nearby", GetNearbyAsync).AllowAnonymous();
        projects.MapGet("/{id:guid}", GetAsync).AllowAnonymous();
        projects.MapPut("/{id:guid}", PublishAsync);
        projects.MapPost("/{id:guid}/commitments", CommitAsync);
        projects.MapDelete("/{id:guid}/commitments/mine", WithdrawAsync);
        projects.MapPost("/{id:guid}/waitlist", JoinWaitlistAsync);
        projects.MapPost("/{id:guid}/close", CloseAsync);
        projects.MapPost("/{id:guid}/cancel", CancelAsync);
        projects.MapPut("/{id:guid}/reviews/{subjectId:guid}", SaveReviewAsync);
    }

    private static async Task<IResult> GetMineAsync(
        ClaimsPrincipal user, Projects projects, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { } viewer)
            return Results.Ok(Array.Empty<MemberCommitmentResponse>());

        List<MemberCommitmentSummary> found = await projects.FindCommitmentsByMemberAsync(viewer.Id, cancellationToken);
        return Results.Ok(found.Select(MemberCommitmentResponse.From).ToArray());
    }

    private static async Task<IResult> GetByMemberAsync(
        Guid memberId, int? page, ClaimsPrincipal user, Projects projects, IMemberDirectory members,
        CancellationToken cancellationToken)
    {
        if (PageNumberValidation.Validate(page) is { } invalidPage)
            return invalidPage;

        MemberSummary? viewer = await members.FindAsync(user, cancellationToken);
        bool seesHidden = CoopMarketAuthPolicies.IsStaff(user) || viewer?.Id == memberId;
        (IReadOnlyList<ProjectSummary> found, bool hasMore) =
            await projects.FindByMemberAsync(memberId, page ?? 1, seesHidden, cancellationToken);
        return Results.Ok(MemberProjectsResponse.From(found, hasMore));
    }

    private static async Task<IResult> GetNearbyAsync(
        [AsParameters] NearbyProjectsQuery query, ClaimsPrincipal user, Projects projects, IMemberDirectory members,
        IBlocks blocks, IReputation reputation, IVerifications verifications, PlaceDirectory places,
        CancellationToken cancellationToken)
    {
        (Area? centre, Dictionary<string, string[]> errors) = ProjectFormValidator.CheckNearby(query, places);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        IReadOnlyCollection<Guid> blocked = user.TryGetAccountId(out string? accountId)
            ? await blocks.FindForAccountAsync(accountId, cancellationToken)
            : [];
        (IReadOnlyList<NearbyProject> found, bool hasMore) = await projects.FindNearbyAsync(
            new NearbyProjectSearchQuery(centre!, query.RadiusKm, query.OpenOnly == true, blocked, query.Page ?? 1),
            cancellationToken);

        Guid[] organisers = [.. found.Select(project => project.OrganiserId).Distinct()];
        Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> membersTask =
            LoadNearbyOrganisersAsync(organisers, members, verifications, cancellationToken);
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync(organisers, cancellationToken);
        await Task.WhenAll(membersTask, reviewsTask);

        (Dictionary<Guid, string> names, Dictionary<Guid, VerificationSummary> verified) = await membersTask;
        return Results.Ok(NearbyProjectsResponse.From(centre!.Name, found, hasMore, names, await reviewsTask, verified));
    }

    private static async Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> LoadNearbyOrganisersAsync(
        Guid[] organisers, IMemberDirectory members, IVerifications verifications, CancellationToken cancellationToken) =>
        (await members.FindNamesAsync(organisers, cancellationToken), await verifications.FindAsync(organisers, cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, Projects projects, ProjectReviews projectReviews, IMemberDirectory members,
        IReputation reputation, IVerifications verifications, IVouches vouches, IBlocks blocks,
        CancellationToken cancellationToken)
    {
        Task<ProjectDetails?> projectTask = projects.FindAsync(id, cancellationToken);
        Task<MemberSummary?> viewerTask = members.FindAsync(user, cancellationToken);
        await Task.WhenAll(projectTask, viewerTask);

        if (await projectTask is not { } project)
            return Results.NotFound();

        MemberSummary? viewer = await viewerTask;
        CommitmentStatus? yourCommitmentStatus = viewer is null
            ? null
            : await projectReviews.FindCommitmentStatusAsync(id, viewer.Id, cancellationToken);
        bool isYours = viewer?.Id == project.OrganiserId;
        bool isCommittedVolunteer = yourCommitmentStatus == CommitmentStatus.Committed;

        if (project.IsHidden && !CoopMarketAuthPolicies.IsStaff(user) && !isYours && !isCommittedVolunteer)
            return Results.NotFound();

        Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified, int VouchCount)> organiserTask =
            LoadOrganiserAsync(project.OrganiserId, viewer, members, verifications, vouches, cancellationToken);
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync([project.OrganiserId], cancellationToken);
        await Task.WhenAll(organiserTask, reviewsTask);

        (MemberSummary? organiser, Dictionary<Guid, VerificationSummary> verified, int vouchCount) = await organiserTask;
        if (organiser is null && !isCommittedVolunteer)
            return Results.NotFound();

        MemberSummary organiserSummary = organiser ?? new MemberSummary(project.OrganiserId, "A former member", null, false);
        bool isBlocked = viewer is not null && !isYours && organiser is not null &&
                         await blocks.AreBlockedAsync(viewer.Id, organiser.Id, cancellationToken);

        bool isParticipant = isYours || isCommittedVolunteer;
        IReadOnlyList<ProjectReviewTargetResponse> reviewTargets = project.Status == ProjectStatus.Closed && viewer is not null && isParticipant
            ? await LoadReviewTargetsAsync(project, viewer.Id, isYours, organiser is not null ? organiser.DisplayName : null, projectReviews, members, cancellationToken)
            : [];
        IReadOnlyList<ProjectVolunteerResponse> volunteers = isYours
            ? await LoadVolunteersAsync(project.Id, projects, members, reputation, verifications, cancellationToken)
            : [];
        int waitlistCount = isYours
            ? volunteers.Count(volunteer => volunteer.Status == CommitmentStatus.Waitlisted)
            : await projects.CountWaitlistedAsync(project.Id, cancellationToken);

        return Results.Ok(ProjectResponse.From(
            project, organiserSummary, viewer, projects.Today, isBlocked, await reviewsTask,
            verified, vouchCount, yourCommitmentStatus, isParticipant, waitlistCount, reviewTargets, volunteers));
    }

    private static async Task<IReadOnlyList<ProjectVolunteerResponse>> LoadVolunteersAsync(
        Guid projectId, Projects projects, IMemberDirectory members, IReputation reputation,
        IVerifications verifications, CancellationToken cancellationToken)
    {
        List<ProjectVolunteerRow> rows = await projects.FindActiveCommitmentsAsync(projectId, cancellationToken);
        if (rows.Count == 0)
            return [];

        Guid[] volunteerIds = [.. rows.Select(row => row.MemberId).Distinct()];
        Task<(Dictionary<Guid, string> Names, Dictionary<Guid, VerificationSummary> Verified)> membersTask =
            LoadNearbyOrganisersAsync(volunteerIds, members, verifications, cancellationToken);
        Task<Dictionary<Guid, ReviewSummary>> reviewsTask = reputation.FindAsync(volunteerIds, cancellationToken);
        await Task.WhenAll(membersTask, reviewsTask);

        (Dictionary<Guid, string> names, Dictionary<Guid, VerificationSummary> verified) = await membersTask;
        Dictionary<Guid, ReviewSummary> reviews = await reviewsTask;
        return
        [
            .. rows.Select(row => new ProjectVolunteerResponse(
                row.MemberId,
                names.GetValueOrDefault(row.MemberId, "A former member"),
                row.Status,
                row.Note,
                row.CreatedAtUtc,
                reviews.GetValueOrDefault(row.MemberId),
                verified.GetValueOrDefault(row.MemberId)))
        ];
    }

    private static async Task<IReadOnlyList<ProjectReviewTargetResponse>> LoadReviewTargetsAsync(
        ProjectDetails project, Guid viewerId, bool isOrganiser, string? organiserName,
        ProjectReviews projectReviews, IMemberDirectory members, CancellationToken cancellationToken)
    {
        List<ProjectReview> existing = await projectReviews.FindForProjectAsync(project.Id, cancellationToken);
        if (!isOrganiser)
        {
            ProjectReview? yours = existing.SingleOrDefault(review => review.AuthorId == viewerId && review.SubjectId == project.OrganiserId);
            ProjectReview? theirs = existing.SingleOrDefault(review => review.AuthorId == project.OrganiserId && review.SubjectId == viewerId);
            return
            [
                new ProjectReviewTargetResponse(
                    project.OrganiserId,
                    organiserName,
                    yours is null ? null : ProjectReviewItemResponse.From(yours, "You"),
                    theirs is null ? null : ProjectReviewItemResponse.From(theirs, organiserName))
            ];
        }

        List<Guid> volunteers = await projectReviews.FindCommittedVolunteerIdsAsync(project.Id, cancellationToken);
        Dictionary<Guid, string> names = await members.FindNamesAsync(volunteers, cancellationToken);
        return
        [
            .. volunteers.Select(volunteerId =>
            {
                string? name = names.GetValueOrDefault(volunteerId);
                ProjectReview? yours = existing.SingleOrDefault(review => review.AuthorId == viewerId && review.SubjectId == volunteerId);
                ProjectReview? theirs = existing.SingleOrDefault(review => review.AuthorId == volunteerId && review.SubjectId == viewerId);
                return new ProjectReviewTargetResponse(
                    volunteerId,
                    name,
                    yours is null ? null : ProjectReviewItemResponse.From(yours, "You"),
                    theirs is null ? null : ProjectReviewItemResponse.From(theirs, name));
            })
        ];
    }

    private static async Task<(MemberSummary? Member, Dictionary<Guid, VerificationSummary> Verified, int VouchCount)> LoadOrganiserAsync(
        Guid organiserId, MemberSummary? viewer, IMemberDirectory members, IVerifications verifications, IVouches vouches,
        CancellationToken cancellationToken)
    {
        MemberSummary? found = viewer?.Id == organiserId ? viewer : await members.FindAsync(organiserId, cancellationToken);
        return found is null
            ? (null, [], 0)
            : (found, await verifications.FindAsync([found.Id], cancellationToken), await vouches.CountAsync(found.Id, cancellationToken));
    }

    private static async Task<IResult> PublishAsync(
        Guid id, ProjectRequest request, ClaimsPrincipal user, Projects projects, IMemberDirectory members,
        PlaceDirectory places, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        (CheckedProjectForm? details, Dictionary<string, string[]> errors) =
            ProjectFormValidator.Check(request, projects.Today, places);
        if (details is null)
            return Results.ValidationProblem(errors);

        await projects.PublishAsync(details.ToProject(id, memberId, clock.GetUtcNow()), cancellationToken);
        return ApiResults.NoContentOrConflict((await projects.FindAsync(id, cancellationToken))?.OrganiserId == memberId);
    }

    private static async Task<IResult> CommitAsync(
        Guid id, CommitProjectRequest? request, ClaimsPrincipal user, Projects projects,
        IMemberDirectory members, IBlocks blocks, CancellationToken cancellationToken)
    {
        string? note = request?.Note?.Trim();
        if (note is { Length: > VolunteerCommitment.NoteMaxLength })
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["note"] = [$"Enter a note of up to {VolunteerCommitment.NoteMaxLength} characters."]
            });

        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        ProjectDetails? project = await projects.FindAsync(id, cancellationToken);
        if (project is null || project.IsHidden)
            return Results.NotFound();

        if (project.OrganiserId != memberId && await blocks.AreBlockedAsync(memberId, project.OrganiserId, cancellationToken))
            return Results.Conflict();

        return await projects.CommitAsync(id, memberId, note, cancellationToken) switch
        {
            CommitOutcome.Committed => Results.NoContent(),
            CommitOutcome.NotFound => Results.NotFound(),
            CommitOutcome.Full => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Project full",
                detail: "This project is fully subscribed."),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> WithdrawAsync(
        Guid id, ClaimsPrincipal user, Projects projects, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        return await projects.WithdrawAsync(id, memberId, cancellationToken) switch
        {
            WithdrawOutcome.Withdrawn => Results.NoContent(),
            WithdrawOutcome.NotFound => Results.NotFound(),
            WithdrawOutcome.DatePassed => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Project date has passed",
                detail: "This project's date has already passed, so you can no longer withdraw online. Please contact the project organiser."),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> JoinWaitlistAsync(
        Guid id, CommitProjectRequest? request, ClaimsPrincipal user, Projects projects,
        IMemberDirectory members, IBlocks blocks, CancellationToken cancellationToken)
    {
        string? note = request?.Note?.Trim();
        if (note is { Length: > VolunteerCommitment.NoteMaxLength })
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["note"] = [$"Enter a note of up to {VolunteerCommitment.NoteMaxLength} characters."]
            });

        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        ProjectDetails? project = await projects.FindAsync(id, cancellationToken);
        if (project is null || project.IsHidden)
            return Results.NotFound();

        if (project.OrganiserId != memberId && await blocks.AreBlockedAsync(memberId, project.OrganiserId, cancellationToken))
            return Results.Conflict();

        return await projects.JoinWaitlistAsync(id, memberId, note, cancellationToken) switch
        {
            WaitlistOutcome.Waitlisted => Results.NoContent(),
            WaitlistOutcome.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> CancelAsync(
        Guid id, ClaimsPrincipal user, Projects projects, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        return await projects.CancelAsync(id, memberId, cancellationToken) switch
        {
            CancelOutcome.Cancelled => Results.NoContent(),
            CancelOutcome.NotFound => Results.NotFound(),
            CancelOutcome.Forbidden => Results.Forbid(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> CloseAsync(
        Guid id, ClaimsPrincipal user, Projects projects, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        return await projects.CloseAsync(id, memberId, cancellationToken) switch
        {
            CloseOutcome.Closed => Results.NoContent(),
            CloseOutcome.NotFound => Results.NotFound(),
            CloseOutcome.Forbidden => Results.Forbid(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> SaveReviewAsync(
        Guid id, Guid subjectId, ProjectReviewRequest form, ClaimsPrincipal user,
        ProjectReviews projectReviews, IMemberDirectory members, CancellationToken cancellationToken)
    {
        if (await members.FindAsync(user, cancellationToken) is not { IsSuspended: false, Id: var memberId })
            return Results.Forbid();

        string comment = form.Comment?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (form.Rating is not (>= 1 and <= ProjectReview.BestRating))
            errors["rating"] = [$"Choose a rating from 1 to {ProjectReview.BestRating}."];
        if (comment.Length is 0 or > ProjectReview.CommentMaxLength)
            errors["comment"] = [$"Write a review of up to {ProjectReview.CommentMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        return await projectReviews.SaveAsync(id, memberId, subjectId, form.Rating!.Value, comment, cancellationToken) switch
        {
            ProjectReviewOutcome.Saved => Results.NoContent(),
            ProjectReviewOutcome.NotFound => Results.NotFound(),
            ProjectReviewOutcome.Forbidden => Results.Forbid(),
            _ => Results.Conflict()
        };
    }
}
