using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing;

internal enum ProjectReviewOutcome
{
    Saved,
    NotFound,
    Forbidden,
    Conflict
}

internal sealed class ProjectReviews(
    SharingDbContext db, AlertSender<SharingDbContext> alerts, TimeProvider clock) : IProjectReputation
{
    public Task<List<ProjectReview>> FindForProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
        db.ProjectReviews.AsNoTracking()
            .Where(review => review.ProjectId == projectId)
            .ToListAsync(cancellationToken);

    public Task<List<Guid>> FindCommittedVolunteerIdsAsync(Guid projectId, CancellationToken cancellationToken) =>
        db.VolunteerCommitments.AsNoTracking()
            .Where(commitment => commitment.ProjectId == projectId && commitment.Status == CommitmentStatus.Committed)
            .OrderBy(commitment => commitment.CreatedAtUtc)
            .ThenBy(commitment => commitment.Id)
            .Select(commitment => commitment.MemberId)
            .ToListAsync(cancellationToken);

    public Task<CommitmentStatus?> FindCommitmentStatusAsync(
        Guid projectId, Guid memberId, CancellationToken cancellationToken) =>
        db.VolunteerCommitments.AsNoTracking()
            .Where(commitment => commitment.ProjectId == projectId && commitment.MemberId == memberId)
            .Select(commitment => (CommitmentStatus?)commitment.Status)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<Dictionary<Guid, ReviewTotals>> FindTotalsAsync(
        IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
            return [];

        var found = await db.ProjectReviews.AsNoTracking()
            .Where(review => memberIds.Contains(review.SubjectId))
            .GroupBy(review => review.SubjectId)
            .Select(group => new
            {
                MemberId = group.Key,
                Count = group.Count(),
                Sum = group.Sum(review => (long)review.Rating)
            })
            .ToListAsync(cancellationToken);

        return found.ToDictionary(row => row.MemberId, row => new ReviewTotals(row.Count, row.Sum));
    }

    public async Task<IReadOnlyList<MemberReviewEntry>> FindAboutAsync(
        Guid memberId, int take, CancellationToken cancellationToken) =>
        await db.ProjectReviews.AsNoTracking()
            .Where(review => review.SubjectId == memberId)
            .OrderByDescending(review => review.CreatedAtUtc)
            .ThenBy(review => review.ProjectId)
            .Take(take)
            .Select(review => new MemberReviewEntry(
                review.ProjectId, review.AuthorId, review.Rating, review.Comment,
                review.CreatedAtUtc, review.EditedAtUtc))
            .ToListAsync(cancellationToken);

    public async Task<ProjectReviewOutcome> SaveAsync(
        Guid projectId, Guid authorId, Guid subjectId, int rating, string comment, CancellationToken cancellationToken)
    {
        CommunityProject? project = await db.Projects.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
        if (project is null)
            return ProjectReviewOutcome.NotFound;

        bool isOrganiser = project.OrganiserId == authorId;
        List<Guid> committedVolunteers = await FindCommittedVolunteerIdsAsync(projectId, cancellationToken);
        bool isVolunteer = committedVolunteers.Contains(authorId);
        if (!isOrganiser && !isVolunteer)
            return ProjectReviewOutcome.Forbidden;

        if (!project.CanReview)
            return ProjectReviewOutcome.Conflict;

        bool validTarget = isOrganiser
            ? committedVolunteers.Contains(subjectId)
            : subjectId == project.OrganiserId;
        if (!validTarget)
            return ProjectReviewOutcome.Conflict;

        if (await EditAsync(projectId, authorId, subjectId, rating, comment, cancellationToken))
            return ProjectReviewOutcome.Saved;

        DateTimeOffset now = clock.GetUtcNow();
        db.ProjectReviews.Add(new ProjectReview
        {
            ProjectId = projectId,
            AuthorId = authorId,
            SubjectId = subjectId,
            Rating = rating,
            Comment = comment,
            CreatedAtUtc = now
        });
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = subjectId,
            Kind = AlertKind.ProjectReviewReceived,
            SubjectId = project.Id,
            Title = project.Title,
            ActorId = authorId,
            CreatedAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // The same form was sent twice.
            db.ChangeTracker.Clear();
            await EditAsync(projectId, authorId, subjectId, rating, comment, cancellationToken);
            return ProjectReviewOutcome.Saved;
        }

        await alerts.DeliverAsync(cancellationToken);
        return ProjectReviewOutcome.Saved;
    }

    private async Task<bool> EditAsync(
        Guid projectId, Guid authorId, Guid subjectId, int rating, string comment, CancellationToken cancellationToken)
    {
        ProjectReview? review = await db.ProjectReviews.SingleOrDefaultAsync(
            existing => existing.ProjectId == projectId &&
                        existing.AuthorId == authorId &&
                        existing.SubjectId == subjectId,
            cancellationToken);
        if (review is null)
            return false;

        if (review.Rating != rating || review.Comment != comment)
        {
            review.Rating = rating;
            review.Comment = comment;
            review.EditedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }
}
