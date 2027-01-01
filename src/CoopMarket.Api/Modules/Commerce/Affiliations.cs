using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Pagination;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

/// <summary>Wholesaler discovery and salesperson–wholesaler affiliation requests and agreements.</summary>
internal sealed class Affiliations(
    CommerceDbContext db, IMemberDirectory members, AlertSender<CommerceDbContext> alerts, TimeProvider clock)
{
    public const int PageSize = 20;
    public const int QueryMaxLength = 120;

    private const char LikeEscapeChar = '\\';

    public async Task<(IReadOnlyList<WholesalerDirectoryItem> Wholesalers, bool HasMore)> FindWholesalersAsync(
        Guid salespersonMemberId, string? query, int page, CancellationToken cancellationToken)
    {
        IQueryable<Business> businesses = ActiveWholesalerBusinesses()
            .Where(business => business.OwnerMemberId != salespersonMemberId);

        string trimmed = query?.Trim() ?? "";
        if (trimmed.Length > 0)
        {
            string pattern = $"%{EscapeLike(trimmed)}%";
            businesses = businesses.Where(business => EF.Functions.Like(business.Name, pattern, LikeEscapeChar.ToString()));
        }

        var (pageItems, hasMore) = await businesses
            .OrderBy(business => business.Name)
            .ThenBy(business => business.Id)
            .Select(business => new { business.Id, business.Name, business.Place })
            .ToOffsetPageAsync(page, PageSize, cancellationToken);
        Guid[] businessIds = [.. pageItems.Select(item => item.Id)];

        Dictionary<Guid, (Guid Id, AffiliationStatus Status)> existing = businessIds.Length == 0
            ? []
            : (await db.Affiliations.AsNoTracking()
                .Where(affiliation =>
                    affiliation.SalespersonMemberId == salespersonMemberId
                    && businessIds.Contains(affiliation.BusinessId)
                    && (affiliation.Status == AffiliationStatus.Pending || affiliation.Status == AffiliationStatus.Accepted))
                .Select(affiliation => new { affiliation.BusinessId, affiliation.Id, affiliation.Status })
                .ToListAsync(cancellationToken))
                .ToDictionary(item => item.BusinessId, item => (item.Id, item.Status));

        WholesalerDirectoryItem[] items = [.. pageItems.Select(item =>
        {
            bool hasAffiliation = existing.TryGetValue(item.Id, out (Guid Id, AffiliationStatus Status) match);
            return new WholesalerDirectoryItem(
                item.Id,
                item.Name,
                item.Place,
                hasAffiliation ? match.Id : null,
                hasAffiliation ? match.Status : null);
        })];

        return (items, hasMore);
    }

    // Limit both lists before joining names. UNION ALL doesn't promise to preserve their order.
    private static IQueryable<Affiliation> Pages(IQueryable<Affiliation> scoped, int activePage, int pendingPage)
    {
        // Match Guid.CompareTo when reordering the two pages in memory, including the extra row.
        var active = scoped.Where(item => item.Status == AffiliationStatus.Accepted)
            .OrderByDescending(item => item.DecidedAtUtc).ThenBy(item => item.Id.ToString())
            .Skip((activePage - 1) * PageSize).Take(PageSize + 1);
        var pending = scoped.Where(item => item.Status == AffiliationStatus.Pending)
            .OrderByDescending(item => item.RequestedAtUtc).ThenBy(item => item.Id.ToString())
            .Skip((pendingPage - 1) * PageSize).Take(PageSize + 1);
        return active.Concat(pending);
    }

    public async Task<SalespersonAffiliationsSnapshot> GetForSalespersonAsync(
        Guid salespersonMemberId, CancellationToken cancellationToken, int activePage = 1, int pendingPage = 1)
    {
        var scoped = db.Affiliations.AsNoTracking().Where(item => item.SalespersonMemberId == salespersonMemberId);
        List<SalespersonAffiliationItem> items = await (
                from affiliation in Pages(scoped, activePage, pendingPage)
                join business in db.Businesses.AsNoTracking() on affiliation.BusinessId equals business.Id
                select new SalespersonAffiliationItem(
                    affiliation.Id,
                    business.Id,
                    business.Name,
                    business.Place,
                    affiliation.Status,
                    affiliation.Note,
                    affiliation.RequestedAtUtc,
                    affiliation.DecidedAtUtc))
            .ToListAsync(cancellationToken);

        SalespersonAffiliationItem[] active =
        [
            .. items.Where(item => item.Status == AffiliationStatus.Accepted)
                .OrderByDescending(item => item.DecidedAtUtc)
                .ThenBy(item => item.Id)
        ];
        SalespersonAffiliationItem[] pending =
        [
            .. items.Where(item => item.Status == AffiliationStatus.Pending)
                .OrderByDescending(item => item.RequestedAtUtc)
                .ThenBy(item => item.Id)
        ];

        return new SalespersonAffiliationsSnapshot([.. active.Take(PageSize)], [.. pending.Take(PageSize)])
        {
            MoreActive = active.Length > PageSize, MorePending = pending.Length > PageSize
        };
    }

    public async Task<WholesalerAffiliationsSnapshot> GetForWholesalerAsync(
        Guid wholesalerMemberId, CancellationToken cancellationToken, int activePage = 1, int pendingPage = 1)
    {
        var business = await db.Businesses.AsNoTracking()
            .Where(profile => profile.OwnerMemberId == wholesalerMemberId)
            .Select(profile => new { profile.Id, profile.Name, profile.IsComplete })
            .SingleOrDefaultAsync(cancellationToken);

        var scoped = db.Affiliations.AsNoTracking().Where(item => item.WholesalerMemberId == wholesalerMemberId);
        List<WholesalerAffiliationRow> rows = await Pages(scoped, activePage, pendingPage)
            .Select(affiliation => new WholesalerAffiliationRow(
                affiliation.Id,
                affiliation.SalespersonMemberId,
                affiliation.Status,
                affiliation.Note,
                affiliation.RequestedAtUtc,
                affiliation.DecidedAtUtc))
            .ToListAsync(cancellationToken);

        var pending = rows.Where(row => row.Status == AffiliationStatus.Pending)
            .OrderByDescending(row => row.RequestedAtUtc).ThenBy(row => row.Id).ToArray();
        var active = rows.Where(row => row.Status == AffiliationStatus.Accepted)
            .OrderByDescending(row => row.DecidedAtUtc).ThenBy(row => row.Id).ToArray();
        Guid[] salespersonIds = [.. pending.Take(PageSize).Concat(active.Take(PageSize))
            .Select(row => row.SalespersonMemberId).Distinct()];
        Dictionary<Guid, string> names = salespersonIds.Length == 0
            ? []
            : await members.FindNamesAsync(salespersonIds, cancellationToken);

        return new WholesalerAffiliationsSnapshot(business?.Id, business?.Name, business?.IsComplete ?? false,
            [.. pending.Take(PageSize).Select(ToItem)], [.. active.Take(PageSize).Select(ToItem)])
        {
            MoreActive = active.Length > PageSize, MorePending = pending.Length > PageSize
        };

        WholesalerAffiliationItem ToItem(WholesalerAffiliationRow row) => new(
            row.Id, row.SalespersonMemberId, names.GetValueOrDefault(row.SalespersonMemberId),
            row.Status, row.Note, row.RequestedAtUtc, row.DecidedAtUtc);
    }

    public async Task<AffiliationOutcome> RequestAsync(
        Guid affiliationId, Guid salespersonMemberId, Guid businessId, string? note, CancellationToken cancellationToken)
    {
        (string? normalizedNote, AffiliationOutcome? invalid) = ValidateRequest(businessId, note);
        if (invalid is not null)
            return invalid;

        var target = await ActiveWholesalerBusinesses()
            .Where(business => business.Id == businessId)
            .Select(business => new { business.Id, business.OwnerMemberId, business.Name })
            .SingleOrDefaultAsync(cancellationToken);

        if (target is null)
            return AffiliationOutcome.NotFound();

        if (target.OwnerMemberId == salespersonMemberId)
            return AffiliationOutcome.Conflict();

        // Guard against a suspension or departure that hasn't propagated to Businesses.IsHidden yet.
        if (await members.FindAsync(target.OwnerMemberId, cancellationToken) is not { IsSuspended: false })
            return AffiliationOutcome.NotFound();

        DateTimeOffset now = clock.GetUtcNow();
        db.Affiliations.Add(new Affiliation
        {
            Id = affiliationId,
            BusinessId = target.Id,
            WholesalerMemberId = target.OwnerMemberId,
            SalespersonMemberId = salespersonMemberId,
            Status = AffiliationStatus.Pending,
            Note = normalizedNote,
            RequestedAtUtc = now
        });
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = target.OwnerMemberId,
            Kind = AlertKind.AffiliationRequested,
            SubjectId = affiliationId,
            Title = TruncateAlertTitle(target.Name),
            ActorId = salespersonMemberId,
            CreatedAtUtc = now
        });

        return await SaveRequestAsync(affiliationId, salespersonMemberId, businessId, cancellationToken);
    }

    public async Task<AffiliationOutcome> DecideAsync(
        Guid affiliationId, Guid wholesalerMemberId, bool accept, CancellationToken cancellationToken)
    {
        Affiliation? affiliation = await db.Affiliations
            .SingleOrDefaultAsync(item => item.Id == affiliationId, cancellationToken);
        if (affiliation is null)
            return AffiliationOutcome.NotFound();
        if (affiliation.WholesalerMemberId != wholesalerMemberId)
            return AffiliationOutcome.Forbidden();
        if (affiliation.Status != AffiliationStatus.Pending)
            return AffiliationOutcome.Conflict();

        return await PersistTransitionWithAlertAsync(
            affiliation,
            affiliation.SalespersonMemberId,
            wholesalerMemberId,
            accept ? AlertKind.AffiliationAccepted : AlertKind.AffiliationDeclined,
            (item, now) =>
            {
                item.Status = accept ? AffiliationStatus.Accepted : AffiliationStatus.Declined;
                item.DecidedAtUtc = now;
            },
            cancellationToken);
    }

    public async Task<AffiliationOutcome> EndAsync(
        Guid affiliationId, Guid actorMemberId, CommerceRole activeRole, CancellationToken cancellationToken)
    {
        Affiliation? affiliation = await db.Affiliations
            .SingleOrDefaultAsync(item => item.Id == affiliationId, cancellationToken);
        if (affiliation is null)
            return AffiliationOutcome.NotFound();

        (Guid recipientId, AlertKind kind, AffiliationOutcome? failure) =
            ResolveEndTransition(affiliation, actorMemberId, activeRole);
        if (failure is not null)
            return failure;

        SalesTerritoryAssignment[] activeAssignments = affiliation.Status == AffiliationStatus.Accepted
            ? await db.SalesTerritoryAssignments
                .Where(a => a.WholesalerBusinessId == affiliation.BusinessId
                            && a.SalespersonMemberId == affiliation.SalespersonMemberId)
                .ToArrayAsync(cancellationToken)
            : [];

        return await PersistTransitionWithAlertAsync(
            affiliation,
            recipientId,
            actorMemberId,
            kind,
            (item, now) =>
            {
                item.Status = AffiliationStatus.Ended;
                item.EndedAtUtc = now;
                item.EndedByMemberId = actorMemberId;
                foreach (SalesTerritoryAssignment assignment in activeAssignments)
                {
                    db.SalesTerritoryAssignments.Remove(assignment);
                    db.SalesTerritoryAssignmentAudits.Add(new SalesTerritoryAssignmentAudit
                    {
                        Id = Guid.NewGuid(),
                        TerritoryId = assignment.TerritoryId,
                        WholesalerBusinessId = assignment.WholesalerBusinessId,
                        SalespersonMemberId = assignment.SalespersonMemberId,
                        Action = TerritoryAssignmentAction.Unassigned,
                        ActorMemberId = actorMemberId,
                        OccurredAtUtc = now
                    });
                }
            },
            cancellationToken);
    }

    private IQueryable<Business> ActiveWholesalerBusinesses() =>
        from business in db.Businesses.AsNoTracking()
        join role in db.MemberRoles.AsNoTracking() on business.OwnerMemberId equals role.MemberId
        where role.Role == CommerceRole.Wholesaler
              && business.IsComplete
              && !business.IsHidden
        select business;

    private static (string? NormalizedNote, AffiliationOutcome? InvalidOutcome) ValidateRequest(Guid businessId, string? note)
    {
        Dictionary<string, string[]> errors = [];
        if (businessId == Guid.Empty)
            errors["businessId"] = ["Choose a wholesaler."];

        string? normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalizedNote is not null && normalizedNote.Length > Affiliation.NoteMaxLength)
            errors["note"] = [$"Enter a note of up to {Affiliation.NoteMaxLength} characters."];

        return errors.Count > 0 ? (null, AffiliationOutcome.Invalid(errors)) : (normalizedNote, null);
    }

    private async Task<AffiliationOutcome> SaveRequestAsync(
        Guid affiliationId, Guid salespersonMemberId, Guid businessId, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateKey(error))
        {
            db.ChangeTracker.Clear();
            bool sameRequest = await db.Affiliations.AsNoTracking().AnyAsync(
                existing => existing.Id == affiliationId
                            && existing.SalespersonMemberId == salespersonMemberId
                            && existing.BusinessId == businessId,
                cancellationToken);
            return sameRequest ? AffiliationOutcome.Ok() : AffiliationOutcome.Conflict();
        }

        await alerts.DeliverAsync(cancellationToken);
        return AffiliationOutcome.Ok();
    }

    private static (Guid RecipientId, AlertKind Kind, AffiliationOutcome? Failure) ResolveEndTransition(
        Affiliation affiliation, Guid actorMemberId, CommerceRole activeRole) => activeRole switch
    {
        CommerceRole.Wholesaler when affiliation.WholesalerMemberId != actorMemberId =>
            (default, default, AffiliationOutcome.Forbidden()),
        CommerceRole.Wholesaler when affiliation.Status != AffiliationStatus.Accepted =>
            (default, default, AffiliationOutcome.Conflict()),
        CommerceRole.Wholesaler =>
            (affiliation.SalespersonMemberId, AlertKind.AffiliationEndedByWholesaler, null),

        CommerceRole.Salesperson when affiliation.SalespersonMemberId != actorMemberId =>
            (default, default, AffiliationOutcome.Forbidden()),
        CommerceRole.Salesperson when affiliation.Status is not (AffiliationStatus.Accepted or AffiliationStatus.Pending) =>
            (default, default, AffiliationOutcome.Conflict()),
        CommerceRole.Salesperson =>
            (affiliation.WholesalerMemberId, AlertKind.AffiliationEndedBySalesperson, null),

        _ => (default, default, AffiliationOutcome.Forbidden())
    };

    private async Task<AffiliationOutcome> PersistTransitionWithAlertAsync(
        Affiliation affiliation,
        Guid recipientMemberId,
        Guid actorMemberId,
        AlertKind alertKind,
        Action<Affiliation, DateTimeOffset> applyTransition,
        CancellationToken cancellationToken)
    {
        string businessName = await db.Businesses.AsNoTracking()
            .Where(business => business.Id == affiliation.BusinessId)
            .Select(business => business.Name)
            .SingleOrDefaultAsync(cancellationToken) ?? "";

        DateTimeOffset now = clock.GetUtcNow();
        applyTransition(affiliation, now);
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = recipientMemberId,
            Kind = alertKind,
            SubjectId = affiliation.Id,
            Title = TruncateAlertTitle(businessName),
            ActorId = actorMemberId,
            CreatedAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return AffiliationOutcome.Conflict();
        }

        await alerts.DeliverAsync(cancellationToken);
        return AffiliationOutcome.Ok();
    }

    private static string TruncateAlertTitle(string name) =>
        name.Length <= OutgoingAlert.DefaultTitleLimit ? name : name[..OutgoingAlert.DefaultTitleLimit];

    private static string EscapeLike(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);

    private sealed record WholesalerAffiliationRow(
        Guid Id, Guid SalespersonMemberId, AffiliationStatus Status, string? Note,
        DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);
}

internal sealed record WholesalerDirectoryItem(
    Guid BusinessId, string Name, string Place, Guid? AffiliationId, AffiliationStatus? AffiliationStatus);

internal sealed record SalespersonAffiliationItem(
    Guid Id, Guid BusinessId, string BusinessName, string Place, AffiliationStatus Status, string? Note,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);

internal sealed record SalespersonAffiliationsSnapshot(
    IReadOnlyList<SalespersonAffiliationItem> Active, IReadOnlyList<SalespersonAffiliationItem> Pending)
{
    public bool MoreActive { get; init; }
    public bool MorePending { get; init; }
}

internal sealed record WholesalerAffiliationItem(
    Guid Id, Guid SalespersonMemberId, string? SalespersonName, AffiliationStatus Status, string? Note,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);

internal sealed record WholesalerAffiliationsSnapshot(
    Guid? BusinessId, string? BusinessName, bool IsBusinessComplete,
    IReadOnlyList<WholesalerAffiliationItem> Pending, IReadOnlyList<WholesalerAffiliationItem> Active)
{
    public bool MoreActive { get; init; }
    public bool MorePending { get; init; }
}

internal enum AffiliationOutcomeKind
{
    Ok,
    Invalid,
    NotFound,
    Forbidden,
    Conflict
}

internal sealed class AffiliationOutcome
{
    private AffiliationOutcome(AffiliationOutcomeKind kind, Dictionary<string, string[]>? errors = null)
    {
        Kind = kind;
        Errors = errors;
    }

    public AffiliationOutcomeKind Kind { get; }
    public Dictionary<string, string[]>? Errors { get; }

    public static AffiliationOutcome Ok() => new(AffiliationOutcomeKind.Ok);
    public static AffiliationOutcome Invalid(Dictionary<string, string[]> errors) => new(AffiliationOutcomeKind.Invalid, errors);
    public static AffiliationOutcome NotFound() => new(AffiliationOutcomeKind.NotFound);
    public static AffiliationOutcome Forbidden() => new(AffiliationOutcomeKind.Forbidden);
    public static AffiliationOutcome Conflict() => new(AffiliationOutcomeKind.Conflict);
}
