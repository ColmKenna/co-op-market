using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record SaveTerritoryInput(string? Name, string? Description, string[]? Counties);

internal sealed record AssignTerritorySalespersonInput(Guid SalespersonMemberId);

internal sealed record TerritoryAssignedSalespersonDto(
    Guid SalespersonMemberId,
    string SalespersonName,
    DateTimeOffset AssignedAtUtc);

internal sealed record TerritorySalespersonOptionDto(
    Guid SalespersonMemberId,
    string SalespersonName);

internal sealed record TerritoryAuditEntryDto(
    Guid Id,
    Guid TerritoryId,
    string TerritoryName,
    Guid SalespersonMemberId,
    string SalespersonName,
    TerritoryAssignmentAction Action,
    DateTimeOffset OccurredAtUtc);

internal sealed record TerritoryDto(
    Guid Id,
    string Name,
    string? Description,
    string[] Counties,
    bool IsActive,
    int AssignedSalespersonCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? DeactivatedAtUtc,
    TerritoryAssignedSalespersonDto[] AssignedSalespeople);

internal sealed record TerritoriesViewDto(
    TerritoryDto[] Territories,
    string[] AvailableCounties,
    TerritorySalespersonOptionDto[] ActiveAffiliatedSalespeople,
    TerritoryAuditEntryDto[] AuditTrail);

internal sealed record SalespersonAssignedTerritoryDto(
    Guid TerritoryId,
    string TerritoryName,
    string? Description,
    string[] Counties,
    Guid WholesalerBusinessId,
    string WholesalerName,
    DateTimeOffset AssignedAtUtc);

/// <summary>Creates, updates, deactivates, and assigns salespeople to Wholesaler-owned sales territories.</summary>
internal sealed class Territories(
    CommerceDbContext db,
    IMemberDirectory members,
    AlertSender<CommerceDbContext> alerts,
    TimeProvider clock)
{
    public static string[] NormalizeCounties(string[]? raw, out string? error)
    {
        error = null;
        if (raw is null || raw.Length == 0)
        {
            error = "Choose at least one county for this territory.";
            return [];
        }

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in raw)
        {
            string trimmed = entry?.Trim() ?? "";
            if (trimmed.Length == 0)
                continue;
            string? canonical = DeliveryRegions.Counties.FirstOrDefault(
                c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
            {
                error = $"'{trimmed}' is not a recognised county.";
                return [];
            }
            if (seen.Add(canonical))
                normalized.Add(canonical);
        }

        if (normalized.Count == 0)
        {
            error = "Choose at least one county for this territory.";
            return [];
        }

        normalized.Sort(StringComparer.OrdinalIgnoreCase);
        return [.. normalized];
    }

    public async Task<IResult> ListAsync(Guid wholesalerMemberId, CancellationToken token)
    {
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTerritory[] rows = await db.SalesTerritories.AsNoTracking()
            .Include(t => t.Counties)
            .Where(t => t.WholesalerBusinessId == business.Id)
            .OrderByDescending(t => t.IsActive)
            .ThenBy(t => t.Name)
            .AsSplitQuery()
            .ToArrayAsync(token);

        SalesTerritoryAssignment[] assignments = await db.SalesTerritoryAssignments.AsNoTracking()
            .Where(a => a.WholesalerBusinessId == business.Id)
            .OrderBy(a => a.AssignedAtUtc)
            .ToArrayAsync(token);

        Guid[] affiliatedIds = await db.Affiliations.AsNoTracking()
            .Where(a => a.BusinessId == business.Id && a.Status == AffiliationStatus.Accepted)
            .Select(a => a.SalespersonMemberId)
            .Distinct()
            .ToArrayAsync(token);

        SalesTerritoryAssignmentAudit[] audits = await db.SalesTerritoryAssignmentAudits.AsNoTracking()
            .Where(a => a.WholesalerBusinessId == business.Id)
            .OrderByDescending(a => a.OccurredAtUtc)
            .Take(50)
            .ToArrayAsync(token);

        Guid[] allMemberIds =
        [
            .. assignments.Select(a => a.SalespersonMemberId)
                .Concat(affiliatedIds)
                .Concat(audits.Select(a => a.SalespersonMemberId))
                .Distinct()
        ];
        Dictionary<Guid, string> memberNames = allMemberIds.Length == 0
            ? []
            : await members.FindNamesAsync(allMemberIds, token);

        Dictionary<Guid, TerritoryAssignedSalespersonDto[]> byTerritory = assignments
            .GroupBy(a => a.TerritoryId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(a => new TerritoryAssignedSalespersonDto(
                    a.SalespersonMemberId,
                    memberNames.GetValueOrDefault(a.SalespersonMemberId) ?? "Former member",
                    a.AssignedAtUtc)).ToArray());

        Dictionary<Guid, string> territoryNames = rows.ToDictionary(t => t.Id, t => t.Name);

        TerritoryDto[] items =
        [
            .. rows.Select(t => ToDto(t, byTerritory.GetValueOrDefault(t.Id) ?? []))
        ];
        TerritorySalespersonOptionDto[] options =
        [
            .. affiliatedIds
                .Select(id => new TerritorySalespersonOptionDto(id, memberNames.GetValueOrDefault(id) ?? "Former member"))
                .OrderBy(o => o.SalespersonName, StringComparer.OrdinalIgnoreCase)
        ];
        TerritoryAuditEntryDto[] auditDtos =
        [
            .. audits.Select(a => new TerritoryAuditEntryDto(
                a.Id,
                a.TerritoryId,
                territoryNames.GetValueOrDefault(a.TerritoryId) ?? "Territory",
                a.SalespersonMemberId,
                memberNames.GetValueOrDefault(a.SalespersonMemberId) ?? "Former member",
                a.Action,
                a.OccurredAtUtc))
        ];
        string[] counties = [.. DeliveryRegions.Counties.OrderBy(c => c, StringComparer.OrdinalIgnoreCase)];
        return Results.Ok(new TerritoriesViewDto(items, counties, options, auditDtos));
    }

    public async Task<IResult> CreateAsync(
        Guid wholesalerMemberId, SaveTerritoryInput input, CancellationToken token)
    {
        if (ValidateInput(input, out string name, out string? description, out string[] counties) is { } errors)
            return Results.ValidationProblem(errors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        string normalizedName = name.ToUpperInvariant();
        bool duplicate = await db.SalesTerritories.AsNoTracking().AnyAsync(
            t => t.WholesalerBusinessId == business.Id && t.NormalizedName == normalizedName, token);
        if (duplicate)
            return Results.Conflict(new { message = "A territory with that name already exists for your business." });

        DateTimeOffset now = clock.GetUtcNow();
        var territory = new SalesTerritory
        {
            Id = Guid.NewGuid(),
            WholesalerBusinessId = business.Id,
            Name = name,
            NormalizedName = normalizedName,
            Description = description,
            IsActive = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        foreach (string county in counties)
            territory.Counties.Add(new SalesTerritoryCounty { TerritoryId = territory.Id, County = county });

        db.SalesTerritories.Add(territory);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException ex) when (SqlErrorChecks.IsDuplicateKey(ex))
        {
            return Results.Conflict(new { message = "A territory with that name already exists for your business." });
        }

        return Results.Created($"/api/v1/commerce/territories/{territory.Id}", ToDto(territory, []));
    }

    public async Task<IResult> UpdateAsync(
        Guid id, Guid wholesalerMemberId, SaveTerritoryInput input, CancellationToken token)
    {
        if (ValidateInput(input, out string name, out string? description, out string[] counties) is { } errors)
            return Results.ValidationProblem(errors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTerritory? territory = await db.SalesTerritories
            .Include(t => t.Counties)
            .SingleOrDefaultAsync(t => t.Id == id && t.WholesalerBusinessId == business.Id, token);
        if (territory is null)
            return Results.NotFound();
        if (!territory.IsActive)
            return Results.Conflict(new { message = "Inactive territories cannot be edited." });

        string normalizedName = name.ToUpperInvariant();
        bool duplicate = await db.SalesTerritories.AsNoTracking().AnyAsync(
            t => t.WholesalerBusinessId == business.Id && t.Id != id && t.NormalizedName == normalizedName, token);
        if (duplicate)
            return Results.Conflict(new { message = "A territory with that name already exists for your business." });

        DateTimeOffset now = clock.GetUtcNow();
        territory.Name = name;
        territory.NormalizedName = normalizedName;
        territory.Description = description;
        territory.UpdatedAtUtc = now;

        territory.Counties.RemoveAll(c => !counties.Contains(c.County, StringComparer.OrdinalIgnoreCase));
        var existing = new HashSet<string>(territory.Counties.Select(c => c.County), StringComparer.OrdinalIgnoreCase);
        foreach (string county in counties)
        {
            if (existing.Add(county))
                territory.Counties.Add(new SalesTerritoryCounty { TerritoryId = territory.Id, County = county });
        }

        SalesTerritoryAssignment[] assigned = await db.SalesTerritoryAssignments.AsNoTracking()
            .Where(a => a.TerritoryId == territory.Id)
            .ToArrayAsync(token);
        foreach (SalesTerritoryAssignment assignment in assigned)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = assignment.SalespersonMemberId,
                Kind = AlertKind.TerritoryUpdated,
                SubjectId = territory.Id,
                Title = Truncate(territory.Name, OutgoingAlert.DefaultTitleLimit),
                ActorId = wholesalerMemberId,
                CreatedAtUtc = now
            });
        }

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException ex) when (SqlErrorChecks.IsDuplicateKey(ex))
        {
            return Results.Conflict(new { message = "A territory with that name already exists for your business." });
        }

        if (assigned.Length > 0)
            await alerts.DeliverAsync(token);

        Dictionary<Guid, string> names = assigned.Length == 0
            ? []
            : await members.FindNamesAsync([.. assigned.Select(a => a.SalespersonMemberId).Distinct()], token);
        TerritoryAssignedSalespersonDto[] assignedDtos =
        [
            .. assigned.Select(a => new TerritoryAssignedSalespersonDto(
                a.SalespersonMemberId,
                names.GetValueOrDefault(a.SalespersonMemberId) ?? "Former member",
                a.AssignedAtUtc))
        ];
        return Results.Ok(ToDto(territory, assignedDtos));
    }

    public async Task<IResult> DeactivateAsync(Guid id, Guid wholesalerMemberId, CancellationToken token)
    {
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTerritory? territory = await db.SalesTerritories
            .Include(t => t.Counties)
            .SingleOrDefaultAsync(t => t.Id == id && t.WholesalerBusinessId == business.Id, token);
        if (territory is null)
            return Results.NotFound();
        if (!territory.IsActive)
            return Results.Ok(ToDto(territory, []));

        bool hasAssigned = await db.SalesTerritoryAssignments.AsNoTracking()
            .AnyAsync(a => a.TerritoryId == territory.Id, token);
        if (hasAssigned)
            return Results.Conflict(new { message = "Remove all assigned salespeople before deactivating this territory." });

        DateTimeOffset now = clock.GetUtcNow();
        territory.IsActive = false;
        territory.DeactivatedAtUtc = now;
        territory.UpdatedAtUtc = now;
        await db.SaveChangesAsync(token);
        return Results.Ok(ToDto(territory, []));
    }

    public async Task<IResult> AssignSalespersonAsync(
        Guid territoryId, Guid wholesalerMemberId, AssignTerritorySalespersonInput input, CancellationToken token)
    {
        if (input.SalespersonMemberId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["salespersonMemberId"] = ["Choose an affiliated salesperson."]
            });
        }

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTerritory? territory = await db.SalesTerritories.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == territoryId && t.WholesalerBusinessId == business.Id, token);
        if (territory is null)
            return Results.NotFound();
        if (!territory.IsActive)
            return Results.Conflict(new { message = "Cannot assign salespeople to an inactive territory." });

        bool affiliated = await db.Affiliations.AsNoTracking().AnyAsync(
            a => a.BusinessId == business.Id
                 && a.SalespersonMemberId == input.SalespersonMemberId
                 && a.Status == AffiliationStatus.Accepted,
            token);
        if (!affiliated)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["salespersonMemberId"] = ["Only salespeople with an active affiliation can be assigned."]
            });
        }

        bool alreadyAssigned = await db.SalesTerritoryAssignments.AsNoTracking().AnyAsync(
            a => a.TerritoryId == territoryId && a.SalespersonMemberId == input.SalespersonMemberId, token);
        if (alreadyAssigned)
            return Results.Conflict(new { message = "This salesperson is already assigned to this territory." });

        DateTimeOffset now = clock.GetUtcNow();
        db.SalesTerritoryAssignments.Add(new SalesTerritoryAssignment
        {
            TerritoryId = territory.Id,
            SalespersonMemberId = input.SalespersonMemberId,
            WholesalerBusinessId = business.Id,
            AssignedByMemberId = wholesalerMemberId,
            AssignedAtUtc = now
        });
        db.SalesTerritoryAssignmentAudits.Add(new SalesTerritoryAssignmentAudit
        {
            Id = Guid.NewGuid(),
            TerritoryId = territory.Id,
            WholesalerBusinessId = business.Id,
            SalespersonMemberId = input.SalespersonMemberId,
            Action = TerritoryAssignmentAction.Assigned,
            ActorMemberId = wholesalerMemberId,
            OccurredAtUtc = now
        });
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = input.SalespersonMemberId,
            Kind = AlertKind.TerritoryAssigned,
            SubjectId = territory.Id,
            Title = Truncate($"{territory.Name} ({business.Name})", OutgoingAlert.DefaultTitleLimit),
            ActorId = wholesalerMemberId,
            CreatedAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException ex) when (SqlErrorChecks.IsDuplicateKey(ex))
        {
            return Results.Conflict(new { message = "This salesperson is already assigned to this territory." });
        }

        await alerts.DeliverAsync(token);
        Dictionary<Guid, string> names = await members.FindNamesAsync([input.SalespersonMemberId], token);
        return Results.Created(
            $"/api/v1/commerce/territories/{territory.Id}/assignments/{input.SalespersonMemberId}",
            new TerritoryAssignedSalespersonDto(
                input.SalespersonMemberId,
                names.GetValueOrDefault(input.SalespersonMemberId) ?? "Salesperson",
                now));
    }

    public async Task<IResult> UnassignSalespersonAsync(
        Guid territoryId, Guid salespersonId, Guid wholesalerMemberId, CancellationToken token)
    {
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTerritory? territory = await db.SalesTerritories.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == territoryId && t.WholesalerBusinessId == business.Id, token);
        if (territory is null)
            return Results.NotFound();

        SalesTerritoryAssignment? assignment = await db.SalesTerritoryAssignments
            .SingleOrDefaultAsync(a => a.TerritoryId == territoryId && a.SalespersonMemberId == salespersonId, token);
        if (assignment is null)
            return Results.NotFound();

        DateTimeOffset now = clock.GetUtcNow();
        db.SalesTerritoryAssignments.Remove(assignment);
        db.SalesTerritoryAssignmentAudits.Add(new SalesTerritoryAssignmentAudit
        {
            Id = Guid.NewGuid(),
            TerritoryId = territory.Id,
            WholesalerBusinessId = business.Id,
            SalespersonMemberId = salespersonId,
            Action = TerritoryAssignmentAction.Unassigned,
            ActorMemberId = wholesalerMemberId,
            OccurredAtUtc = now
        });
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = salespersonId,
            Kind = AlertKind.TerritoryUnassigned,
            SubjectId = territory.Id,
            Title = Truncate($"{territory.Name} ({business.Name})", OutgoingAlert.DefaultTitleLimit),
            ActorId = wholesalerMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);
        return Results.NoContent();
    }

    public async Task<SalespersonAssignedTerritoryDto[]> ListMineAsync(Guid salespersonMemberId, CancellationToken token)
    {
        var rows = await (
            from assignment in db.SalesTerritoryAssignments.AsNoTracking()
            join territory in db.SalesTerritories.AsNoTracking() on assignment.TerritoryId equals territory.Id
            join business in db.Businesses.AsNoTracking() on assignment.WholesalerBusinessId equals business.Id
            where assignment.SalespersonMemberId == salespersonMemberId
                  && territory.IsActive
                  && !business.IsHidden
            orderby business.Name, territory.Name
            select new
            {
                territory.Id,
                territory.Name,
                territory.Description,
                territory.WholesalerBusinessId,
                WholesalerName = business.Name,
                assignment.AssignedAtUtc
            })
            .ToArrayAsync(token);

        if (rows.Length == 0)
            return [];

        Guid[] territoryIds = [.. rows.Select(r => r.Id).Distinct()];
        Dictionary<Guid, string[]> countiesByTerritory = (await db.SalesTerritoryCounties.AsNoTracking()
            .Where(c => territoryIds.Contains(c.TerritoryId))
            .ToArrayAsync(token))
            .GroupBy(c => c.TerritoryId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(c => c.County).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray());

        return
        [
            .. rows.Select(r => new SalespersonAssignedTerritoryDto(
                r.Id,
                r.Name,
                r.Description,
                countiesByTerritory.GetValueOrDefault(r.Id) ?? [],
                r.WholesalerBusinessId,
                r.WholesalerName,
                r.AssignedAtUtc))
        ];
    }

    private static Dictionary<string, string[]>? ValidateInput(
        SaveTerritoryInput input, out string name, out string? description, out string[] counties)
    {
        var errors = new Dictionary<string, string[]>();
        name = input.Name?.Trim() ?? "";
        description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (name.Length == 0)
            errors["name"] = ["Enter a territory name."];
        else if (name.Length > SalesTerritory.NameMaxLength)
            errors["name"] = [$"Territory name must be at most {SalesTerritory.NameMaxLength} characters."];
        if (description?.Length > SalesTerritory.DescriptionMaxLength)
            errors["description"] = [$"Description must be at most {SalesTerritory.DescriptionMaxLength} characters."];

        counties = NormalizeCounties(input.Counties, out string? countyError);
        if (countyError is not null)
            errors["counties"] = [countyError];

        return errors.Count > 0 ? errors : null;
    }

    private static TerritoryDto ToDto(SalesTerritory t, TerritoryAssignedSalespersonDto[] assigned) => new(
        t.Id,
        t.Name,
        t.Description,
        [.. t.Counties.Select(c => c.County).OrderBy(c => c, StringComparer.OrdinalIgnoreCase)],
        t.IsActive,
        assigned.Length,
        t.CreatedAtUtc,
        t.UpdatedAtUtc,
        t.DeactivatedAtUtc,
        assigned);

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
