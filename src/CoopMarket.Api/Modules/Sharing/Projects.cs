using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing;

internal enum CommitOutcome
{
    Committed,
    NotFound,
    Full,
    NotOpen,
    CannotCommitSelf
}

internal enum CloseOutcome
{
    Closed,
    NotFound,
    Forbidden,
    CannotClose
}

internal enum CancelOutcome
{
    Cancelled,
    NotFound,
    Forbidden,
    CannotCancel
}

internal enum WaitlistOutcome
{
    Waitlisted,
    NotFound,
    NotFull,
    NotOpen,
    AlreadyCommitted,
    CannotWaitlistSelf
}

internal enum WithdrawOutcome
{
    Withdrawn,
    NotFound,
    NotCommitted,
    NotOpen,
    DatePassed
}

internal sealed record MemberCommitmentSummary(
    Guid ProjectId, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, ProjectStatus ProjectStatus, CommitmentStatus CommitmentStatus);

internal sealed record ProjectVolunteerRow(
    Guid MemberId, CommitmentStatus Status, string? Note, DateTimeOffset CreatedAtUtc);

internal sealed record ProjectDetails(
    Guid Id, Guid OrganiserId, string Title, string Description, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, ProjectStatus Status, bool IsHidden,
    DateTimeOffset PublishedAtUtc, DateTimeOffset? ClosedAtUtc)
{
    public int RemainingNeed => Math.Max(0, VolunteersNeeded - CommittedCount);

    public bool IsFullySubscribed =>
        Status == ProjectStatus.FullySubscribed ||
        (Status == ProjectStatus.Open && CommittedCount >= VolunteersNeeded);

    public bool CanClose(DateOnly today) =>
        Status is ProjectStatus.Open or ProjectStatus.FullySubscribed && ProjectDate < today;
}

internal sealed record NearbyProject(
    Guid Id, Guid OrganiserId, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, ProjectStatus Status, int DistanceKm)
{
    public int RemainingNeed => Math.Max(0, VolunteersNeeded - CommittedCount);
}

internal sealed record NearbyProjectSearchQuery(
    Area Centre, int RadiusKm, bool OpenOnly, IReadOnlyCollection<Guid> HiddenOrganisers, int Page);

internal sealed record ProjectSummary(
    Guid Id, string Title, DateOnly ProjectDate, string Area,
    int VolunteersNeeded, int CommittedCount, ProjectStatus Status)
{
    public int RemainingNeed => Math.Max(0, VolunteersNeeded - CommittedCount);
}

internal sealed class Projects(SharingDbContext db, AlertSender<SharingDbContext> alerts, TimeProvider clock) : IProjectDirectory
{
    public const int MemberPageSize = 20;
    public const int NearbyPageSize = 20;

    private const int MaxConcurrencyAttempts = 3;
    private const double EarthDiameterKm = 2 * 6371;
    private const double Radian = Math.PI / 180;

    public DateOnly Today => Ireland.Today(clock);

    public Task<ProjectDetails?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Projects.AsNoTracking()
            .Where(project => project.Id == id)
            .Select(project => new ProjectDetails(
                project.Id, project.OrganiserId, project.Title, project.Description, project.ProjectDate,
                project.Area.Name, project.VolunteersNeeded, project.CommittedCount, project.Status,
                project.IsHidden, project.PublishedAtUtc, project.ClosedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<(IReadOnlyList<ProjectSummary> Projects, bool HasMore)> FindByMemberAsync(
        Guid organiserId, int page, bool includeHidden, CancellationToken cancellationToken) =>
        db.Projects.AsNoTracking()
            .Where(project => project.OrganiserId == organiserId && (includeHidden || !project.IsHidden))
            .OrderByDescending(project => project.PublishedAtUtc)
            .ThenBy(project => project.Id)
            .Select(project => new ProjectSummary(
                project.Id, project.Title, project.ProjectDate, project.Area.Name,
                project.VolunteersNeeded, project.CommittedCount, project.Status))
            .ToOffsetPageAsync(page, MemberPageSize, cancellationToken);

    public async Task<(IReadOnlyList<NearbyProject> Projects, bool HasMore)> FindNearbyAsync(
        NearbyProjectSearchQuery query, CancellationToken cancellationToken)
    {
        BoundingBox bounds = query.Centre.BoundingBoxFor(query.RadiusKm);
        DateOnly today = Today;
        IQueryable<CommunityProject> candidates = FilterNearbyCandidates(query, bounds, today);
        IQueryable<NearbyDistance> withDistance = WithDistanceKm(candidates, query.Centre);

        List<NearbyRow> found = await SelectNearbyPage(withDistance, query.RadiusKm, query.Page)
            .ToListAsync(cancellationToken);

        return (
            [
                .. found.Take(NearbyPageSize).Select(row => new NearbyProject(
                    row.Id, row.OrganiserId, row.Title, row.ProjectDate, row.Area,
                    row.VolunteersNeeded, row.CommittedCount, row.Status, (int)Math.Round(row.DistanceKm)))
            ],
            found.Count > NearbyPageSize);
    }

    /// <summary>Publishes the project. If one with this ID exists, nothing changes.</summary>
    public async Task PublishAsync(CommunityProject project, CancellationToken cancellationToken)
    {
        db.Projects.Add(project);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // The same form was sent twice.
        }
    }

    public async Task<CommitOutcome> CommitAsync(
        Guid projectId, Guid memberId, string? note, CancellationToken cancellationToken)
    {
        string? cleanedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        for (int attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            CommunityProject? project = await db.Projects
                .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
            if (project is null)
                return CommitOutcome.NotFound;
            if (project.OrganiserId == memberId)
                return CommitOutcome.CannotCommitSelf;
            if (project.IsHidden || project.ProjectDate < Today || project.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
                return CommitOutcome.NotOpen;

            VolunteerCommitment? existing = await db.VolunteerCommitments
                .SingleOrDefaultAsync(
                    commitment => commitment.ProjectId == projectId && commitment.MemberId == memberId,
                    cancellationToken);
            if (existing?.Status == CommitmentStatus.Committed)
                return CommitOutcome.Committed;
            if (project.IsFullySubscribed)
                return CommitOutcome.Full;

            DateTimeOffset now = clock.GetUtcNow();
            if (existing is null)
            {
                db.VolunteerCommitments.Add(new VolunteerCommitment
                {
                    ProjectId = projectId,
                    MemberId = memberId,
                    Status = CommitmentStatus.Committed,
                    Note = cleanedNote,
                    CreatedAtUtc = now
                });
            }
            else
            {
                existing.Status = CommitmentStatus.Committed;
                existing.Note = cleanedNote;
                existing.UpdatedAtUtc = now;
            }

            project.CommittedCount++;
            if (project.CommittedCount >= project.VolunteersNeeded)
                project.Status = ProjectStatus.FullySubscribed;

            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = project.OrganiserId,
                Kind = AlertKind.ProjectCommitmentReceived,
                SubjectId = project.Id,
                Title = project.Title,
                ActorId = memberId,
                CreatedAtUtc = now
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
            {
                db.ChangeTracker.Clear();
                continue;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                continue;
            }

            await alerts.DeliverAsync(cancellationToken);
            return CommitOutcome.Committed;
        }

        return CommitOutcome.Full;
    }

    public Task<int> CountWaitlistedAsync(Guid projectId, CancellationToken cancellationToken) =>
        db.VolunteerCommitments.AsNoTracking()
            .CountAsync(
                commitment => commitment.ProjectId == projectId && commitment.Status == CommitmentStatus.Waitlisted,
                cancellationToken);

    public Task<List<MemberCommitmentSummary>> FindCommitmentsByMemberAsync(
        Guid memberId, CancellationToken cancellationToken) =>
        (from commitment in db.VolunteerCommitments.AsNoTracking()
         join project in db.Projects.AsNoTracking() on commitment.ProjectId equals project.Id
         where commitment.MemberId == memberId &&
               (commitment.Status == CommitmentStatus.Committed || commitment.Status == CommitmentStatus.Waitlisted) &&
               !project.IsHidden &&
               project.Status != ProjectStatus.Cancelled
         orderby project.ProjectDate, project.Id
         select new MemberCommitmentSummary(
             project.Id, project.Title, project.ProjectDate, project.Area.Name,
             project.VolunteersNeeded, project.CommittedCount, project.Status, commitment.Status))
        .ToListAsync(cancellationToken);

    public async Task<WithdrawOutcome> WithdrawAsync(
        Guid projectId, Guid memberId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            CommunityProject? project = await db.Projects
                .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
            if (project is null)
                return WithdrawOutcome.NotFound;

            VolunteerCommitment? commitment = await db.VolunteerCommitments
                .SingleOrDefaultAsync(
                    row => row.ProjectId == projectId && row.MemberId == memberId,
                    cancellationToken);
            if (commitment is null || commitment.Status is not (CommitmentStatus.Committed or CommitmentStatus.Waitlisted))
                return WithdrawOutcome.NotCommitted;
            if (project.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
                return WithdrawOutcome.NotOpen;
            if (project.ProjectDate < Today)
                return WithdrawOutcome.DatePassed;

            DateTimeOffset now = clock.GetUtcNow();
            bool wasCommitted = commitment.Status == CommitmentStatus.Committed;
            bool wasFull = project.IsFullySubscribed;
            commitment.Status = CommitmentStatus.Withdrawn;
            commitment.UpdatedAtUtc = now;

            if (wasCommitted)
            {
                project.CommittedCount = Math.Max(0, project.CommittedCount - 1);
                if (project.Status == ProjectStatus.FullySubscribed && project.CommittedCount < project.VolunteersNeeded)
                    project.Status = ProjectStatus.Open;

                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = project.OrganiserId,
                    Kind = AlertKind.ProjectCommitmentWithdrawn,
                    SubjectId = project.Id,
                    Title = project.Title,
                    ActorId = memberId,
                    CreatedAtUtc = now
                });

                if (wasFull && project.Status == ProjectStatus.Open)
                {
                    List<Guid> waitlisted = await db.VolunteerCommitments.AsNoTracking()
                        .Where(row => row.ProjectId == projectId && row.Status == CommitmentStatus.Waitlisted)
                        .Select(row => row.MemberId)
                        .ToListAsync(cancellationToken);
                    db.OutgoingAlerts.AddRange(waitlisted.Select(waitlistedId => new OutgoingAlert
                    {
                        MemberId = waitlistedId,
                        Kind = AlertKind.ProjectSpotOpened,
                        SubjectId = project.Id,
                        Title = project.Title,
                        ActorId = null,
                        CreatedAtUtc = now
                    }));
                }
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                continue;
            }

            if (wasCommitted)
                await alerts.DeliverAsync(cancellationToken);
            return WithdrawOutcome.Withdrawn;
        }

        return WithdrawOutcome.NotOpen;
    }

    public async Task<WaitlistOutcome> JoinWaitlistAsync(
        Guid projectId, Guid memberId, string? note, CancellationToken cancellationToken)
    {
        string? cleanedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        for (int attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            CommunityProject? project = await db.Projects
                .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
            if (project is null)
                return WaitlistOutcome.NotFound;
            if (project.OrganiserId == memberId)
                return WaitlistOutcome.CannotWaitlistSelf;
            if (project.IsHidden || project.ProjectDate < Today || project.Status is ProjectStatus.Closed or ProjectStatus.Cancelled)
                return WaitlistOutcome.NotOpen;

            VolunteerCommitment? existing = await db.VolunteerCommitments
                .SingleOrDefaultAsync(
                    commitment => commitment.ProjectId == projectId && commitment.MemberId == memberId,
                    cancellationToken);
            if (existing?.Status == CommitmentStatus.Committed)
                return WaitlistOutcome.AlreadyCommitted;
            if (existing?.Status == CommitmentStatus.Waitlisted)
                return WaitlistOutcome.Waitlisted;
            if (!project.IsFullySubscribed)
                return WaitlistOutcome.NotFull;

            DateTimeOffset now = clock.GetUtcNow();
            if (existing is null)
            {
                db.VolunteerCommitments.Add(new VolunteerCommitment
                {
                    ProjectId = projectId,
                    MemberId = memberId,
                    Status = CommitmentStatus.Waitlisted,
                    Note = cleanedNote,
                    CreatedAtUtc = now
                });
            }
            else
            {
                existing.Status = CommitmentStatus.Waitlisted;
                existing.Note = cleanedNote;
                existing.UpdatedAtUtc = now;
            }

            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = project.OrganiserId,
                Kind = AlertKind.ProjectWaitlistJoined,
                SubjectId = project.Id,
                Title = project.Title,
                ActorId = memberId,
                CreatedAtUtc = now
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
            {
                db.ChangeTracker.Clear();
                continue;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                continue;
            }

            await alerts.DeliverAsync(cancellationToken);
            return WaitlistOutcome.Waitlisted;
        }

        return WaitlistOutcome.NotOpen;
    }

    public Task<List<ProjectVolunteerRow>> FindActiveCommitmentsAsync(Guid projectId, CancellationToken cancellationToken) =>
        db.VolunteerCommitments.AsNoTracking()
            .Where(commitment =>
                commitment.ProjectId == projectId &&
                (commitment.Status == CommitmentStatus.Committed || commitment.Status == CommitmentStatus.Waitlisted))
            .OrderBy(commitment => commitment.Status)
            .ThenBy(commitment => commitment.CreatedAtUtc)
            .ThenBy(commitment => commitment.Id)
            .Select(commitment => new ProjectVolunteerRow(
                commitment.MemberId, commitment.Status, commitment.Note, commitment.CreatedAtUtc))
            .ToListAsync(cancellationToken);

    public async Task<CancelOutcome> CancelAsync(
        Guid projectId, Guid organiserId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            CommunityProject? project = await db.Projects
                .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
            if (project is null)
                return CancelOutcome.NotFound;
            if (project.OrganiserId != organiserId)
                return CancelOutcome.Forbidden;
            if (project.Status == ProjectStatus.Cancelled)
                return CancelOutcome.Cancelled;
            if (project.Status == ProjectStatus.Closed)
                return CancelOutcome.CannotCancel;

            DateTimeOffset now = clock.GetUtcNow();
            project.Status = ProjectStatus.Cancelled;
            project.CommittedCount = 0;

            List<VolunteerCommitment> commitments = await db.VolunteerCommitments
                .Where(commitment =>
                    commitment.ProjectId == projectId &&
                    (commitment.Status == CommitmentStatus.Committed || commitment.Status == CommitmentStatus.Waitlisted))
                .ToListAsync(cancellationToken);
            foreach (VolunteerCommitment commitment in commitments)
            {
                commitment.Status = CommitmentStatus.Released;
                commitment.UpdatedAtUtc = now;
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = commitment.MemberId,
                    Kind = AlertKind.ProjectCancelled,
                    SubjectId = project.Id,
                    Title = project.Title,
                    ActorId = organiserId,
                    CreatedAtUtc = now
                });
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                continue;
            }

            await alerts.DeliverAsync(cancellationToken);
            return CancelOutcome.Cancelled;
        }

        return CancelOutcome.CannotCancel;
    }

    public async Task<CloseOutcome> CloseAsync(
        Guid projectId, Guid organiserId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            CommunityProject? project = await db.Projects
                .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
            if (project is null)
                return CloseOutcome.NotFound;
            if (project.OrganiserId != organiserId)
                return CloseOutcome.Forbidden;
            if (project.Status == ProjectStatus.Closed)
                return CloseOutcome.Closed;
            if (!project.CanClose(Today))
                return CloseOutcome.CannotClose;

            DateTimeOffset now = clock.GetUtcNow();
            project.Status = ProjectStatus.Closed;
            project.ClosedAtUtc = now;

            List<Guid> volunteers = await db.VolunteerCommitments.AsNoTracking()
                .Where(commitment => commitment.ProjectId == projectId && commitment.Status == CommitmentStatus.Committed)
                .Select(commitment => commitment.MemberId)
                .ToListAsync(cancellationToken);
            db.OutgoingAlerts.AddRange(volunteers.Select(volunteerId => new OutgoingAlert
            {
                MemberId = volunteerId,
                Kind = AlertKind.ProjectClosed,
                SubjectId = project.Id,
                Title = project.Title,
                ActorId = organiserId,
                CreatedAtUtc = now
            }));

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                continue;
            }

            await alerts.DeliverAsync(cancellationToken);
            return CloseOutcome.Closed;
        }

        return CloseOutcome.CannotClose;
    }

    Task IProjectDirectory.SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken) =>
        db.Projects.Where(project => project.OrganiserId == memberId && project.IsHidden != isHidden)
            .ExecuteUpdateAsync(update => update.SetProperty(project => project.IsHidden, isHidden), cancellationToken);

    async Task IProjectDirectory.EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        DateOnly today = Today;
        DateTimeOffset now = clock.GetUtcNow();

        await db.VolunteerCommitments
            .Where(commitment => commitment.MemberId == memberId && commitment.Note != null)
            .ExecuteUpdateAsync(update => update.SetProperty(commitment => commitment.Note, (string?)null), cancellationToken);

        List<Guid> activeProjectIds = await db.VolunteerCommitments.AsNoTracking()
            .Where(commitment => commitment.MemberId == memberId && commitment.Status == CommitmentStatus.Committed)
            .Join(
                db.Projects.Where(project =>
                    project.ProjectDate >= today &&
                    (project.Status == ProjectStatus.Open || project.Status == ProjectStatus.FullySubscribed)),
                commitment => commitment.ProjectId,
                project => project.Id,
                (commitment, _) => commitment.ProjectId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (Guid projectId in activeProjectIds)
            await ReleaseDepartingVolunteerAsync(projectId, memberId, today, now, cancellationToken);

        // Delete empty projects organised by the departing member.
        await db.Projects
            .Where(project =>
                project.OrganiserId == memberId &&
                !project.Commitments.Any() &&
                !project.Reviews.Any())
            .ExecuteDeleteAsync(cancellationToken);

        // Hide and cancel any remaining open/fully-subscribed projects with commitments or history.
        await db.Projects
            .Where(project =>
                project.OrganiserId == memberId &&
                (project.Status == ProjectStatus.Open || project.Status == ProjectStatus.FullySubscribed))
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(project => project.IsHidden, true)
                    .SetProperty(project => project.Status, ProjectStatus.Cancelled),
                cancellationToken);

        await db.VolunteerCommitments
            .Where(commitment =>
                (commitment.Status == CommitmentStatus.Committed || commitment.Status == CommitmentStatus.Waitlisted) &&
                db.Projects.Any(project =>
                    project.Id == commitment.ProjectId &&
                    project.OrganiserId == memberId &&
                    project.Status == ProjectStatus.Cancelled))
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(commitment => commitment.Status, CommitmentStatus.Released)
                    .SetProperty(commitment => commitment.UpdatedAtUtc, now),
                cancellationToken);
    }

    private async Task ReleaseDepartingVolunteerAsync(
        Guid projectId, Guid memberId, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            CommunityProject? project = await db.Projects
                .SingleOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken);
            if (project is null || project.ProjectDate < today ||
                project.Status is not (ProjectStatus.Open or ProjectStatus.FullySubscribed))
                return;

            VolunteerCommitment? commitment = await db.VolunteerCommitments
                .SingleOrDefaultAsync(
                    row => row.ProjectId == projectId && row.MemberId == memberId && row.Status == CommitmentStatus.Committed,
                    cancellationToken);
            if (commitment is null)
                return;

            commitment.Status = CommitmentStatus.Released;
            commitment.UpdatedAtUtc = now;
            project.CommittedCount = Math.Max(0, project.CommittedCount - 1);
            if (project.Status == ProjectStatus.FullySubscribed && project.CommittedCount < project.VolunteersNeeded)
                project.Status = ProjectStatus.Open;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private IQueryable<CommunityProject> FilterNearbyCandidates(
        NearbyProjectSearchQuery query, BoundingBox bounds, DateOnly today)
    {
        IReadOnlyCollection<Guid> hiddenOrganisers = query.HiddenOrganisers;
        bool openOnly = query.OpenOnly;

        IQueryable<CommunityProject> source = hiddenOrganisers.Count == 0
            ? db.Projects
            : db.Projects.Where(project => !hiddenOrganisers.Contains(project.OrganiserId));

        return source.AsNoTracking().Where(project =>
            !project.IsHidden &&
            project.ProjectDate >= today &&
            (project.Status == ProjectStatus.Open || (!openOnly && project.Status == ProjectStatus.FullySubscribed)) &&
            project.Area.Latitude >= bounds.MinLatitude && project.Area.Latitude <= bounds.MaxLatitude &&
            project.Area.Longitude >= bounds.MinLongitude && project.Area.Longitude <= bounds.MaxLongitude);
    }

    private static IQueryable<NearbyDistance> WithDistanceKm(IQueryable<CommunityProject> candidates, Area centre)
    {
        double latitude = centre.Latitude, longitude = centre.Longitude, shrink = Math.Cos(centre.Latitude * Radian);
        return candidates.Select(project => new NearbyDistance
        {
            Project = project,
            DistanceKm = EarthDiameterKm * Math.Asin(Math.Sqrt(
                Math.Pow(Math.Sin((project.Area.Latitude - latitude) * Radian / 2), 2) +
                (shrink * Math.Cos(project.Area.Latitude * Radian) *
                 Math.Pow(Math.Sin((project.Area.Longitude - longitude) * Radian / 2), 2))))
        });
    }

    private static IQueryable<NearbyRow> SelectNearbyPage(
        IQueryable<NearbyDistance> nearby, int radiusKm, int page) =>
        nearby
            .Where(near => near.DistanceKm <= radiusKm)
            .OrderBy(near => near.DistanceKm)
            .ThenBy(near => near.Project.ProjectDate)
            .ThenByDescending(near => near.Project.PublishedAtUtc)
            .ThenBy(near => near.Project.Id)
            .Skip((page - 1) * NearbyPageSize)
            .Take(NearbyPageSize + 1)
            .Select(near => new NearbyRow(
                near.Project.Id,
                near.Project.OrganiserId,
                near.Project.Title,
                near.Project.ProjectDate,
                near.Project.Area.Name,
                near.Project.VolunteersNeeded,
                near.Project.CommittedCount,
                near.Project.Status,
                near.DistanceKm));

    private sealed class NearbyDistance
    {
        public required CommunityProject Project { get; init; }
        public required double DistanceKm { get; init; }
    }

    private sealed record NearbyRow(
        Guid Id, Guid OrganiserId, string Title, DateOnly ProjectDate, string Area,
        int VolunteersNeeded, int CommittedCount, ProjectStatus Status, double DistanceKm);
}
