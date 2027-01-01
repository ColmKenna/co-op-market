using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record CreateTradeLocationInput(
    string? Name,
    string? AddressLine1,
    string? AddressLine2,
    string? Town,
    string? County,
    string? Postcode,
    string? ContactName,
    string? ContactPhone,
    Guid? RetailerBusinessId = null,
    Guid? PrimarySalespersonMemberId = null);

internal sealed record AssignPrimarySalespersonInput(Guid? SalespersonMemberId);

internal sealed record TradeLocationDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string Name,
    string AddressLine1,
    string? AddressLine2,
    string Town,
    string County,
    string? Postcode,
    string? ContactName,
    string? ContactPhone,
    Guid? RetailerBusinessId,
    Guid? PrimarySalespersonMemberId,
    string? PrimarySalespersonName,
    bool IsPrimaryOutOfTerritory,
    bool IsActive,
    DateTimeOffset? LastVisitedAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

internal sealed record WholesalerLocationsViewDto(
    TradeLocationDto[] Locations,
    TerritorySalespersonOptionDto[] ActiveAffiliatedSalespeople,
    string[] AvailableCounties);

internal sealed record SalespersonLocationSearchItemDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    string Name,
    string AddressLine1,
    string Town,
    string County,
    string? Postcode,
    bool IsOutsidePrimaryTerritory,
    bool IsOnActiveList,
    string AssignmentSource,
    DateTimeOffset? LastVisitedAtUtc);

internal sealed record AssignedLocationItemDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    string Name,
    string AddressLine1,
    string Town,
    string County,
    string? Postcode,
    string AssignmentSource,
    bool IsOutsidePrimaryTerritory,
    DateTimeOffset? LastVisitedAtUtc,
    DateTimeOffset? LastOrderAtUtc);

internal sealed record TerritoryBoundaryDto(
    Guid TerritoryId,
    string TerritoryName,
    Guid WholesalerBusinessId,
    string WholesalerName,
    string[] Counties);

internal sealed record MyLocationsViewDto(
    bool HasActiveAffiliation,
    AssignedLocationItemDto[] Locations,
    TerritoryBoundaryDto[] TerritoryBoundaries,
    int InsideBoundaryCount,
    int OutsideBoundaryCount);

internal sealed record LogLocationVisitInput(
    DateTimeOffset? VisitedAtUtc,
    string? Outcome,
    string? Notes,
    Guid? LinkedOrderId = null);

internal sealed record LinkOrderToVisitInput(Guid OrderId);

internal sealed record LocationVisitDto(
    Guid Id,
    Guid LocationId,
    Guid SalespersonMemberId,
    string SalespersonName,
    DateTimeOffset VisitedAtUtc,
    VisitOutcome Outcome,
    string? Notes,
    bool IsOutOfTerritory,
    Guid? LinkedOrderId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

internal sealed record LocationVisitHistoryDto(
    TradeLocationDto Location,
    string WholesalerName,
    bool IsOutsidePrimaryTerritory,
    LocationVisitDto[] Visits);

/// <summary>Manages Wholesaler trade Locations and primary Salesperson assignments (including out-of-territory).</summary>
internal sealed class TradeLocations(
    CommerceDbContext db,
    IMemberDirectory members,
    IOrderingDirectory ordering,
    AlertSender<CommerceDbContext> alerts,
    TimeProvider clock)
{
    internal async Task<Dictionary<Guid, HashSet<string>>> LoadPrimaryTerritoryCountiesAsync(
        Guid wholesalerBusinessId, IReadOnlyCollection<Guid> salespersonIds, CancellationToken token)
    {
        if (salespersonIds.Count == 0)
            return [];

        Guid[] distinct = [.. salespersonIds.Distinct()];
        var rows = await (
            from assignment in db.SalesTerritoryAssignments.AsNoTracking()
            join territory in db.SalesTerritories.AsNoTracking() on assignment.TerritoryId equals territory.Id
            join county in db.SalesTerritoryCounties.AsNoTracking() on territory.Id equals county.TerritoryId
            where assignment.WholesalerBusinessId == wholesalerBusinessId
                  && territory.IsActive
                  && distinct.Contains(assignment.SalespersonMemberId)
            select new { assignment.SalespersonMemberId, county.County })
            .ToArrayAsync(token);

        var result = new Dictionary<Guid, HashSet<string>>();
        foreach (var row in rows)
        {
            if (!result.TryGetValue(row.SalespersonMemberId, out HashSet<string>? set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                result[row.SalespersonMemberId] = set;
            }
            set.Add(row.County);
        }
        return result;
    }

    internal async Task<bool> IsCountyOutsidePrimaryTerritoryAsync(
        Guid salespersonMemberId, Guid wholesalerBusinessId, string county, CancellationToken token)
    {
        Dictionary<Guid, HashSet<string>> map = await LoadPrimaryTerritoryCountiesAsync(
            wholesalerBusinessId, [salespersonMemberId], token);
        return !map.TryGetValue(salespersonMemberId, out HashSet<string>? counties) || !counties.Contains(county);
    }

    public async Task<IResult> ListForWholesalerAsync(Guid wholesalerMemberId, CancellationToken token)
    {
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        TradeLocation[] locations = await db.TradeLocations.AsNoTracking()
            .Where(l => l.WholesalerBusinessId == business.Id)
            .OrderByDescending(l => l.IsActive)
            .ThenBy(l => l.Name)
            .ToArrayAsync(token);

        Guid[] affiliatedIds = await db.Affiliations.AsNoTracking()
            .Where(a => a.BusinessId == business.Id && a.Status == AffiliationStatus.Accepted)
            .Select(a => a.SalespersonMemberId)
            .Distinct()
            .ToArrayAsync(token);

        Guid[] primaryIds = [.. locations.Where(l => l.PrimarySalespersonMemberId != null).Select(l => l.PrimarySalespersonMemberId!.Value).Distinct()];
        Guid[] allIds = [.. affiliatedIds.Concat(primaryIds).Distinct()];
        Dictionary<Guid, string> memberNames = allIds.Length == 0
            ? []
            : await members.FindNamesAsync(allIds, token);

        Dictionary<Guid, HashSet<string>> countiesByRep =
            await LoadPrimaryTerritoryCountiesAsync(business.Id, primaryIds, token);

        TradeLocationDto[] dtos =
        [
            .. locations.Select(l =>
            {
                bool isOot = l.PrimarySalespersonMemberId is { } pid &&
                    (!countiesByRep.TryGetValue(pid, out HashSet<string>? c) || !c.Contains(l.County));
                string? name = l.PrimarySalespersonMemberId is { } spId
                    ? memberNames.GetValueOrDefault(spId) ?? "Former member"
                    : null;
                return ToDto(l, name, isOot);
            })
        ];

        TerritorySalespersonOptionDto[] options =
        [
            .. affiliatedIds
                .Select(id => new TerritorySalespersonOptionDto(id, memberNames.GetValueOrDefault(id) ?? "Former member"))
                .OrderBy(o => o.SalespersonName, StringComparer.OrdinalIgnoreCase)
        ];

        string[] counties = [.. DeliveryRegions.Counties.OrderBy(c => c, StringComparer.OrdinalIgnoreCase)];
        return Results.Ok(new WholesalerLocationsViewDto(dtos, options, counties));
    }

    public async Task<IResult> CreateAsync(
        Guid wholesalerMemberId, CreateTradeLocationInput input, CancellationToken token)
    {
        var errors = new Dictionary<string, string[]>();
        string name = input.Name?.Trim() ?? "";
        string addressLine1 = input.AddressLine1?.Trim() ?? "";
        string? addressLine2 = NormalizeOptional(input.AddressLine2);
        string town = input.Town?.Trim() ?? "";
        string? rawCounty = input.County?.Trim();
        string? postcode = NormalizeOptional(input.Postcode);
        string? contactName = NormalizeOptional(input.ContactName);
        string? contactPhone = NormalizeOptional(input.ContactPhone);

        if (name.Length == 0 || name.Length > TradeLocation.NameMaxLength)
            errors["name"] = [$"Enter a location name of up to {TradeLocation.NameMaxLength} characters."];
        if (addressLine1.Length == 0 || addressLine1.Length > TradeLocation.AddressLineMaxLength)
            errors["addressLine1"] = [$"Enter an address line of up to {TradeLocation.AddressLineMaxLength} characters."];
        if (addressLine2?.Length > TradeLocation.AddressLineMaxLength)
            errors["addressLine2"] = [$"Address line 2 must be at most {TradeLocation.AddressLineMaxLength} characters."];
        if (town.Length == 0 || town.Length > TradeLocation.TownMaxLength)
            errors["town"] = [$"Enter a town or city of up to {TradeLocation.TownMaxLength} characters."];

        string? canonicalCounty = string.IsNullOrEmpty(rawCounty)
            ? null
            : DeliveryRegions.Counties.FirstOrDefault(c => string.Equals(c, rawCounty, StringComparison.OrdinalIgnoreCase));
        if (canonicalCounty is null)
            errors["county"] = ["Choose a valid county."];

        if (postcode?.Length > TradeLocation.PostcodeMaxLength)
            errors["postcode"] = [$"Postcode must be at most {TradeLocation.PostcodeMaxLength} characters."];
        if (contactName?.Length > TradeLocation.ContactNameMaxLength)
            errors["contactName"] = [$"Contact name must be at most {TradeLocation.ContactNameMaxLength} characters."];
        if (contactPhone?.Length > TradeLocation.ContactPhoneMaxLength)
            errors["contactPhone"] = [$"Contact phone must be at most {TradeLocation.ContactPhoneMaxLength} characters."];

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        Guid? retailerBusinessId = null;
        Guid? retailerMemberId = null;
        if (input.RetailerBusinessId is { } rbid && rbid != Guid.Empty)
        {
            var retailer = await db.Businesses.AsNoTracking()
                .Where(b => b.Id == rbid && !b.IsHidden)
                .Select(b => new { b.Id, b.OwnerMemberId })
                .SingleOrDefaultAsync(token);
            if (retailer is null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["retailerBusinessId"] = ["Retailer business was not found."]
                });
            }
            retailerBusinessId = retailer.Id;
            retailerMemberId = retailer.OwnerMemberId;
        }

        Guid? primaryRepId = input.PrimarySalespersonMemberId is { } pid && pid != Guid.Empty ? pid : null;
        if (primaryRepId is { } repId)
        {
            bool affiliated = await db.Affiliations.AsNoTracking().AnyAsync(
                a => a.BusinessId == business.Id
                     && a.SalespersonMemberId == repId
                     && a.Status == AffiliationStatus.Accepted,
                token);
            if (!affiliated)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["primarySalespersonMemberId"] = ["Only salespeople with an active affiliation can be assigned."]
                });
            }
        }

        DateTimeOffset now = clock.GetUtcNow();
        var location = new TradeLocation
        {
            Id = Guid.NewGuid(),
            WholesalerBusinessId = business.Id,
            RetailerBusinessId = retailerBusinessId,
            RetailerMemberId = retailerMemberId,
            Name = name,
            AddressLine1 = addressLine1,
            AddressLine2 = addressLine2,
            Town = town,
            County = canonicalCounty!,
            Postcode = postcode,
            ContactName = contactName,
            ContactPhone = contactPhone,
            PrimarySalespersonMemberId = primaryRepId,
            PrimaryAssignedAtUtc = primaryRepId is null ? null : now,
            PrimaryAssignedByMemberId = primaryRepId is null ? null : wholesalerMemberId,
            IsActive = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.TradeLocations.Add(location);

        if (primaryRepId is { } assignedId)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = assignedId,
                Kind = AlertKind.LocationPrimaryAssigned,
                SubjectId = location.Id,
                Title = Truncate($"{location.Name} ({business.Name})", OutgoingAlert.DefaultTitleLimit),
                ActorId = wholesalerMemberId,
                CreatedAtUtc = now
            });
        }

        await db.SaveChangesAsync(token);
        if (primaryRepId is not null)
            await alerts.DeliverAsync(token);

        bool isOot = primaryRepId is { } checkId &&
            await IsCountyOutsidePrimaryTerritoryAsync(checkId, business.Id, location.County, token);
        string? primaryName = primaryRepId is { } nmId
            ? (await members.FindNamesAsync([nmId], token)).GetValueOrDefault(nmId)
            : null;
        return Results.Created($"/api/v1/commerce/locations/{location.Id}", ToDto(location, primaryName, isOot));
    }

    public async Task<IResult> AssignPrimarySalespersonAsync(
        Guid locationId, Guid wholesalerMemberId, AssignPrimarySalespersonInput input, CancellationToken token)
    {
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        TradeLocation? location = await db.TradeLocations
            .SingleOrDefaultAsync(l => l.Id == locationId && l.WholesalerBusinessId == business.Id, token);
        if (location is null)
            return Results.NotFound();
        if (!location.IsActive)
            return Results.Conflict(new { message = "Inactive locations cannot be reassigned." });

        Guid? newRepId = input.SalespersonMemberId is { } sid && sid != Guid.Empty ? sid : null;
        if (newRepId is { } repId)
        {
            bool affiliated = await db.Affiliations.AsNoTracking().AnyAsync(
                a => a.BusinessId == business.Id
                     && a.SalespersonMemberId == repId
                     && a.Status == AffiliationStatus.Accepted,
                token);
            if (!affiliated)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["salespersonMemberId"] = ["Only salespeople with an active affiliation can be assigned."]
                });
            }
        }

        Guid? previousRepId = location.PrimarySalespersonMemberId;
        DateTimeOffset now = clock.GetUtcNow();
        bool changed = previousRepId != newRepId;
        if (changed)
        {
            location.PrimarySalespersonMemberId = newRepId;
            location.PrimaryAssignedAtUtc = newRepId is null ? null : now;
            location.PrimaryAssignedByMemberId = newRepId is null ? null : wholesalerMemberId;
            location.UpdatedAtUtc = now;

            string title = Truncate($"{location.Name} ({business.Name})", OutgoingAlert.DefaultTitleLimit);
            if (previousRepId is { } oldId)
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = oldId,
                    Kind = AlertKind.LocationPrimaryUnassigned,
                    SubjectId = location.Id,
                    Title = title,
                    ActorId = wholesalerMemberId,
                    CreatedAtUtc = now
                });
            }
            if (newRepId is { } nextId)
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = nextId,
                    Kind = AlertKind.LocationPrimaryAssigned,
                    SubjectId = location.Id,
                    Title = title,
                    ActorId = wholesalerMemberId,
                    CreatedAtUtc = now
                });
            }

            await db.SaveChangesAsync(token);
            await alerts.DeliverAsync(token);
        }

        bool isOot = newRepId is { } checkId &&
            await IsCountyOutsidePrimaryTerritoryAsync(checkId, business.Id, location.County, token);
        string? primaryName = newRepId is { } nmId
            ? (await members.FindNamesAsync([nmId], token)).GetValueOrDefault(nmId)
            : null;
        return Results.Ok(ToDto(location, primaryName, isOot));
    }

    public async Task<IResult> SearchForSalespersonAsync(
        Guid salespersonMemberId, string? query, Guid? wholesalerId, CancellationToken token)
    {
        Guid[] affiliatedIds = await db.Affiliations.AsNoTracking()
            .Where(a => a.SalespersonMemberId == salespersonMemberId && a.Status == AffiliationStatus.Accepted)
            .Select(a => a.BusinessId)
            .Distinct()
            .ToArrayAsync(token);
        if (affiliatedIds.Length == 0)
            return Results.Ok(new { Items = Array.Empty<SalespersonLocationSearchItemDto>() });

        if (wholesalerId is { } filterId && filterId != Guid.Empty)
        {
            if (!affiliatedIds.Contains(filterId))
                return Results.Ok(new { Items = Array.Empty<SalespersonLocationSearchItemDto>() });
            affiliatedIds = [filterId];
        }

        IQueryable<TradeLocation> q = db.TradeLocations.AsNoTracking()
            .Where(l => l.IsActive && affiliatedIds.Contains(l.WholesalerBusinessId));

        string trimmed = query?.Trim() ?? "";
        if (trimmed.Length > 0)
        {
            string pattern = $"%{EscapeLike(trimmed)}%";
            q = q.Where(l =>
                EF.Functions.Like(l.Name, pattern, "\\") ||
                EF.Functions.Like(l.Town, pattern, "\\") ||
                EF.Functions.Like(l.County, pattern, "\\") ||
                (l.Postcode != null && EF.Functions.Like(l.Postcode, pattern, "\\")));
        }

        TradeLocation[] rows = await q.OrderBy(l => l.Name).Take(50).ToArrayAsync(token);
        if (rows.Length == 0)
            return Results.Ok(new { Items = Array.Empty<SalespersonLocationSearchItemDto>() });

        Guid[] wholesalerIds = [.. rows.Select(r => r.WholesalerBusinessId).Distinct()];
        Dictionary<Guid, string> wholesalerNames = await db.Businesses.AsNoTracking()
            .Where(b => wholesalerIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, token);

        Guid[] locIds = [.. rows.Select(r => r.Id)];
        HashSet<Guid> selfAssignedIds = [.. await db.SalespersonLocationAssignments.AsNoTracking()
            .Where(a => a.SalespersonMemberId == salespersonMemberId && locIds.Contains(a.LocationId))
            .Select(a => a.LocationId)
            .ToArrayAsync(token)];

        Dictionary<Guid, HashSet<string>> territoryCounties =
            await LoadTerritoryCountiesByWholesalerAsync(salespersonMemberId, wholesalerIds, token);

        SalespersonLocationSearchItemDto[] items =
        [
            .. rows.Select(l =>
            {
                bool isAdmin = l.PrimarySalespersonMemberId == salespersonMemberId;
                bool isSelf = selfAssignedIds.Contains(l.Id);
                string source = isAdmin ? "AdminAssigned" : isSelf ? "SelfAssigned" : "None";
                bool isOot = !territoryCounties.TryGetValue(l.WholesalerBusinessId, out HashSet<string>? c)
                             || !c.Contains(l.County);
                return new SalespersonLocationSearchItemDto(
                    l.Id,
                    l.WholesalerBusinessId,
                    wholesalerNames.GetValueOrDefault(l.WholesalerBusinessId) ?? "Wholesaler",
                    l.Name,
                    l.AddressLine1,
                    l.Town,
                    l.County,
                    l.Postcode,
                    isOot,
                    isAdmin || isSelf,
                    source,
                    l.LastVisitedAtUtc);
            })
        ];
        return Results.Ok(new { Items = items });
    }

    public async Task<IResult> GetMyLocationsAsync(
        Guid salespersonMemberId, string? query, CancellationToken token)
    {
        var affiliated = await (
            from aff in db.Affiliations.AsNoTracking()
            join biz in db.Businesses.AsNoTracking() on aff.BusinessId equals biz.Id
            where aff.SalespersonMemberId == salespersonMemberId
                  && aff.Status == AffiliationStatus.Accepted
                  && !biz.IsHidden
            select new { biz.Id, biz.Name })
            .Distinct()
            .ToArrayAsync(token);

        if (affiliated.Length == 0)
            return Results.Ok(new MyLocationsViewDto(false, [], [], 0, 0));

        Guid[] wholesalerIds = [.. affiliated.Select(w => w.Id)];
        Dictionary<Guid, string> wholesalerNames = affiliated.ToDictionary(w => w.Id, w => w.Name);

        var territoryRows = await (
            from assignment in db.SalesTerritoryAssignments.AsNoTracking()
            join territory in db.SalesTerritories.AsNoTracking() on assignment.TerritoryId equals territory.Id
            where assignment.SalespersonMemberId == salespersonMemberId
                  && territory.IsActive
                  && wholesalerIds.Contains(assignment.WholesalerBusinessId)
            orderby territory.Name
            select new { territory.Id, territory.Name, territory.WholesalerBusinessId })
            .ToArrayAsync(token);

        Guid[] territoryIds = [.. territoryRows.Select(t => t.Id).Distinct()];
        Dictionary<Guid, string[]> countiesByTerritory = territoryIds.Length == 0
            ? []
            : (await db.SalesTerritoryCounties.AsNoTracking()
                .Where(c => territoryIds.Contains(c.TerritoryId))
                .ToArrayAsync(token))
                .GroupBy(c => c.TerritoryId)
                .ToDictionary(g => g.Key, g => g.Select(c => c.County).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray());

        TerritoryBoundaryDto[] boundaries =
        [
            .. territoryRows.Select(t => new TerritoryBoundaryDto(
                t.Id,
                t.Name,
                t.WholesalerBusinessId,
                wholesalerNames.GetValueOrDefault(t.WholesalerBusinessId) ?? "Wholesaler",
                countiesByTerritory.GetValueOrDefault(t.Id) ?? []))
        ];

        Dictionary<Guid, HashSet<string>> territoryCountiesByWholesaler = boundaries
            .GroupBy(b => b.WholesalerBusinessId)
            .ToDictionary(
                g => g.Key,
                g => new HashSet<string>(g.SelectMany(b => b.Counties), StringComparer.OrdinalIgnoreCase));

        Guid[] selfAssignedLocIds = await db.SalespersonLocationAssignments.AsNoTracking()
            .Where(a => a.SalespersonMemberId == salespersonMemberId && wholesalerIds.Contains(a.WholesalerBusinessId))
            .Select(a => a.LocationId)
            .ToArrayAsync(token);
        HashSet<Guid> selfSet = [.. selfAssignedLocIds];

        TradeLocation[] candidates = await db.TradeLocations.AsNoTracking()
            .Where(l => l.IsActive && wholesalerIds.Contains(l.WholesalerBusinessId))
            .OrderBy(l => l.Name)
            .ToArrayAsync(token);

        var combined = new List<(TradeLocation Location, string Source, bool IsOot)>();
        foreach (TradeLocation loc in candidates)
        {
            bool isAdmin = loc.PrimarySalespersonMemberId == salespersonMemberId;
            bool isSelf = selfSet.Contains(loc.Id);
            bool inTerritory = territoryCountiesByWholesaler.TryGetValue(loc.WholesalerBusinessId, out HashSet<string>? tc)
                               && tc.Contains(loc.County);

            if (!isAdmin && !isSelf && !inTerritory)
                continue;

            string source = isAdmin ? "AdminAssigned" : isSelf ? "SelfAssigned" : "Territory";
            combined.Add((loc, source, !inTerritory));
        }

        string trimmed = query?.Trim() ?? "";
        if (trimmed.Length > 0)
        {
            combined =
            [
                .. combined.Where(c =>
                    c.Location.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    c.Location.County.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    (c.Location.Postcode?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false))
            ];
        }

        Guid[] buyerIds = [.. combined.Where(c => c.Location.RetailerMemberId != null).Select(c => c.Location.RetailerMemberId!.Value).Distinct()];
        Dictionary<(Guid, Guid), DateTimeOffset> lastOrders =
            await ordering.FindLastOrderDatesAsync(wholesalerIds, buyerIds, token);

        AssignedLocationItemDto[] items =
        [
            .. combined
                .OrderBy(c => c.IsOot ? 1 : 0)
                .ThenBy(c => wholesalerNames.GetValueOrDefault(c.Location.WholesalerBusinessId) ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Location.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c =>
                {
                    DateTimeOffset? lastOrder = c.Location.RetailerMemberId is { } bid
                        && lastOrders.TryGetValue((c.Location.WholesalerBusinessId, bid), out DateTimeOffset ts)
                        ? ts
                        : null;
                    return new AssignedLocationItemDto(
                        c.Location.Id,
                        c.Location.WholesalerBusinessId,
                        wholesalerNames.GetValueOrDefault(c.Location.WholesalerBusinessId) ?? "Wholesaler",
                        c.Location.Name,
                        c.Location.AddressLine1,
                        c.Location.Town,
                        c.Location.County,
                        c.Location.Postcode,
                        c.Source,
                        c.IsOot,
                        c.Location.LastVisitedAtUtc,
                        lastOrder);
                })
        ];

        int insideCount = items.Count(i => !i.IsOutsidePrimaryTerritory);
        int outsideCount = items.Count(i => i.IsOutsidePrimaryTerritory);
        return Results.Ok(new MyLocationsViewDto(true, items, boundaries, insideCount, outsideCount));
    }

    public async Task<IResult> SelfAssignAsync(Guid locationId, Guid salespersonMemberId, CancellationToken token)
    {
        TradeLocation? location = await db.TradeLocations.AsNoTracking()
            .SingleOrDefaultAsync(l => l.Id == locationId && l.IsActive, token);
        if (location is null)
            return Results.NotFound();

        var affiliation = await (
            from aff in db.Affiliations.AsNoTracking()
            join biz in db.Businesses.AsNoTracking() on aff.BusinessId equals biz.Id
            where aff.BusinessId == location.WholesalerBusinessId
                  && aff.SalespersonMemberId == salespersonMemberId
                  && aff.Status == AffiliationStatus.Accepted
                  && !biz.IsHidden
            select new { biz.OwnerMemberId, biz.Name })
            .FirstOrDefaultAsync(token);
        if (affiliation is null)
            return Results.Forbid();

        if (location.PrimarySalespersonMemberId == salespersonMemberId)
            return Results.Conflict(new { message = "This location is already assigned to you." });

        bool exists = await db.SalespersonLocationAssignments.AsNoTracking().AnyAsync(
            a => a.LocationId == locationId && a.SalespersonMemberId == salespersonMemberId, token);
        if (exists)
            return Results.Conflict(new { message = "This location is already on your active list." });

        bool isOot = await IsCountyOutsidePrimaryTerritoryAsync(
            salespersonMemberId, location.WholesalerBusinessId, location.County, token);

        DateTimeOffset now = clock.GetUtcNow();
        db.SalespersonLocationAssignments.Add(new SalespersonLocationAssignment
        {
            LocationId = location.Id,
            SalespersonMemberId = salespersonMemberId,
            WholesalerBusinessId = location.WholesalerBusinessId,
            IsOutOfTerritory = isOot,
            AssignedAtUtc = now
        });
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = affiliation.OwnerMemberId,
            Kind = isOot ? AlertKind.LocationSelfAssignedOutOfTerritory : AlertKind.LocationSelfAssigned,
            SubjectId = location.Id,
            Title = Truncate($"{location.Name} ({location.County})", OutgoingAlert.DefaultTitleLimit),
            ActorId = salespersonMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);

        return Results.Created($"/api/v1/locations/mine/{location.Id}", new
        {
            locationId = location.Id,
            isOutsidePrimaryTerritory = isOot,
            assignmentSource = "SelfAssigned"
        });
    }

    public async Task<IResult> RemoveMineAsync(
        Guid locationId, Guid salespersonMemberId, bool confirmAdminAssigned, CancellationToken token)
    {
        TradeLocation? location = await db.TradeLocations
            .SingleOrDefaultAsync(l => l.Id == locationId, token);
        if (location is null)
            return Results.NotFound();

        Guid? wholesalerOwnerId = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == location.WholesalerBusinessId)
            .Select(b => (Guid?)b.OwnerMemberId)
            .SingleOrDefaultAsync(token);

        SalespersonLocationAssignment? selfRow = await db.SalespersonLocationAssignments
            .SingleOrDefaultAsync(a => a.LocationId == locationId && a.SalespersonMemberId == salespersonMemberId, token);

        bool isAdminAssigned = location.PrimarySalespersonMemberId == salespersonMemberId;
        if (!isAdminAssigned && selfRow is null)
            return Results.NotFound();

        if (isAdminAssigned && !confirmAdminAssigned)
        {
            return Results.Conflict(new
            {
                requiresAdminWarning = true,
                message = "This location was assigned to you by a Wholesaler Admin. Confirm removal to proceed."
            });
        }

        DateTimeOffset now = clock.GetUtcNow();
        if (isAdminAssigned)
        {
            location.PrimarySalespersonMemberId = null;
            location.PrimaryAssignedAtUtc = null;
            location.PrimaryAssignedByMemberId = null;
            location.UpdatedAtUtc = now;
        }
        if (selfRow is not null)
            db.SalespersonLocationAssignments.Remove(selfRow);

        if (wholesalerOwnerId is { } ownerId)
        {
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = ownerId,
                Kind = AlertKind.LocationAssignmentRemovedBySalesperson,
                SubjectId = location.Id,
                Title = Truncate($"{location.Name} ({location.County})", OutgoingAlert.DefaultTitleLimit),
                ActorId = salespersonMemberId,
                CreatedAtUtc = now
            });
        }

        await db.SaveChangesAsync(token);
        if (wholesalerOwnerId is not null)
            await alerts.DeliverAsync(token);
        return Results.NoContent();
    }

    internal async Task<Dictionary<Guid, HashSet<string>>> LoadTerritoryCountiesByWholesalerAsync(
        Guid salespersonMemberId, Guid[] wholesalerIds, CancellationToken token)
    {
        if (wholesalerIds.Length == 0)
            return [];

        var rows = await (
            from assignment in db.SalesTerritoryAssignments.AsNoTracking()
            join territory in db.SalesTerritories.AsNoTracking() on assignment.TerritoryId equals territory.Id
            join county in db.SalesTerritoryCounties.AsNoTracking() on territory.Id equals county.TerritoryId
            where assignment.SalespersonMemberId == salespersonMemberId
                  && territory.IsActive
                  && wholesalerIds.Contains(assignment.WholesalerBusinessId)
            select new { assignment.WholesalerBusinessId, county.County })
            .ToArrayAsync(token);

        var result = new Dictionary<Guid, HashSet<string>>();
        foreach (var row in rows)
        {
            if (!result.TryGetValue(row.WholesalerBusinessId, out HashSet<string>? set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                result[row.WholesalerBusinessId] = set;
            }
            set.Add(row.County);
        }
        return result;
    }

    private static string EscapeLike(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);

    public async Task<IResult> LogVisitAsync(
        Guid locationId, Guid salespersonMemberId, LogLocationVisitInput input, CancellationToken token)
    {
        TradeLocation? location = await db.TradeLocations
            .SingleOrDefaultAsync(l => l.Id == locationId && l.IsActive, token);
        if (location is null)
            return Results.NotFound();

        bool affiliated = await db.Affiliations.AsNoTracking().AnyAsync(
            a => a.BusinessId == location.WholesalerBusinessId
                 && a.SalespersonMemberId == salespersonMemberId
                 && a.Status == AffiliationStatus.Accepted,
            token);
        if (!affiliated)
            return Results.Forbid();

        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset visitedAt = input.VisitedAtUtc ?? now;
        if (visitedAt > now.AddDays(1))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["visitedAtUtc"] = ["Visit date cannot be more than one day in the future."]
            });
        }

        string? notes = NormalizeOptional(input.Notes);
        if (notes?.Length > LocationVisit.NotesMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["notes"] = [$"Notes must be at most {LocationVisit.NotesMaxLength:N0} characters."]
            });
        }

        VisitOutcome outcome;
        Guid? linkedOrderId = input.LinkedOrderId is { } oid && oid != Guid.Empty ? oid : null;
        if (linkedOrderId is not null)
        {
            outcome = VisitOutcome.OrderPlaced;
        }
        else if (!Enum.TryParse(input.Outcome, ignoreCase: true, out outcome) || !Enum.IsDefined(outcome))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["outcome"] = ["Choose a valid visit outcome."]
            });
        }

        bool isOot = await IsCountyOutsidePrimaryTerritoryAsync(
            salespersonMemberId, location.WholesalerBusinessId, location.County, token);

        var visit = new LocationVisit
        {
            Id = Guid.NewGuid(),
            LocationId = location.Id,
            WholesalerBusinessId = location.WholesalerBusinessId,
            SalespersonMemberId = salespersonMemberId,
            VisitedAtUtc = visitedAt,
            Outcome = outcome,
            Notes = notes,
            IsOutOfTerritory = isOot,
            LinkedOrderId = linkedOrderId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.LocationVisits.Add(visit);

        if (location.LastVisitedAtUtc is null || visitedAt > location.LastVisitedAtUtc)
        {
            location.LastVisitedAtUtc = visitedAt;
            location.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(token);
        Dictionary<Guid, string> names = await members.FindNamesAsync([salespersonMemberId], token);
        return Results.Created(
            $"/api/v1/locations/{location.Id}/visits/{visit.Id}",
            new LocationVisitDto(
                visit.Id,
                visit.LocationId,
                visit.SalespersonMemberId,
                names.GetValueOrDefault(salespersonMemberId) ?? "Salesperson",
                visit.VisitedAtUtc,
                visit.Outcome,
                visit.Notes,
                visit.IsOutOfTerritory,
                visit.LinkedOrderId,
                visit.CreatedAtUtc,
                visit.UpdatedAtUtc));
    }

    public async Task<IResult> LinkOrderToVisitAsync(
        Guid locationId, Guid visitId, Guid salespersonMemberId, LinkOrderToVisitInput input, CancellationToken token)
    {
        if (input.OrderId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["orderId"] = ["Provide a valid order ID."]
            });
        }

        LocationVisit? visit = await db.LocationVisits
            .SingleOrDefaultAsync(v => v.Id == visitId && v.LocationId == locationId, token);
        if (visit is null)
            return Results.NotFound();
        if (visit.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        visit.LinkedOrderId = input.OrderId;
        visit.Outcome = VisitOutcome.OrderPlaced;
        visit.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(token);

        Dictionary<Guid, string> names = await members.FindNamesAsync([visit.SalespersonMemberId], token);
        return Results.Ok(new LocationVisitDto(
            visit.Id,
            visit.LocationId,
            visit.SalespersonMemberId,
            names.GetValueOrDefault(visit.SalespersonMemberId) ?? "Salesperson",
            visit.VisitedAtUtc,
            visit.Outcome,
            visit.Notes,
            visit.IsOutOfTerritory,
            visit.LinkedOrderId,
            visit.CreatedAtUtc,
            visit.UpdatedAtUtc));
    }

    public async Task<IResult> GetVisitHistoryAsync(
        Guid locationId, Guid viewerMemberId, CommerceRole activeRole, CancellationToken token)
    {
        TradeLocation? location = await db.TradeLocations.AsNoTracking()
            .SingleOrDefaultAsync(l => l.Id == locationId, token);
        if (location is null)
            return Results.NotFound();

        Business? wholesaler = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == location.WholesalerBusinessId, token);
        if (wholesaler is null)
            return Results.NotFound();

        bool authorized = activeRole == CommerceRole.Wholesaler
            ? wholesaler.OwnerMemberId == viewerMemberId
            : await db.Affiliations.AsNoTracking().AnyAsync(
                a => a.BusinessId == location.WholesalerBusinessId
                     && a.SalespersonMemberId == viewerMemberId
                     && a.Status == AffiliationStatus.Accepted,
                token);
        if (!authorized)
            return Results.Forbid();

        LocationVisit[] visits = await db.LocationVisits.AsNoTracking()
            .Where(v => v.LocationId == locationId)
            .OrderByDescending(v => v.VisitedAtUtc)
            .ThenByDescending(v => v.CreatedAtUtc)
            .ToArrayAsync(token);

        Guid[] memberIds =
        [
            .. visits.Select(v => v.SalespersonMemberId)
                .Concat(location.PrimarySalespersonMemberId is { } pid ? [pid] : [])
                .Distinct()
        ];
        Dictionary<Guid, string> names = memberIds.Length == 0
            ? []
            : await members.FindNamesAsync(memberIds, token);

        bool viewerOot = activeRole == CommerceRole.Salesperson
            ? await IsCountyOutsidePrimaryTerritoryAsync(viewerMemberId, location.WholesalerBusinessId, location.County, token)
            : location.PrimarySalespersonMemberId is { } repId &&
              await IsCountyOutsidePrimaryTerritoryAsync(repId, location.WholesalerBusinessId, location.County, token);

        string? primaryName = location.PrimarySalespersonMemberId is { } pId
            ? names.GetValueOrDefault(pId) ?? "Former member"
            : null;

        LocationVisitDto[] visitDtos =
        [
            .. visits.Select(v => new LocationVisitDto(
                v.Id,
                v.LocationId,
                v.SalespersonMemberId,
                names.GetValueOrDefault(v.SalespersonMemberId) ?? "Former member",
                v.VisitedAtUtc,
                v.Outcome,
                v.Notes,
                v.IsOutOfTerritory,
                v.LinkedOrderId,
                v.CreatedAtUtc,
                v.UpdatedAtUtc))
        ];

        return Results.Ok(new LocationVisitHistoryDto(
            ToDto(location, primaryName, viewerOot),
            wholesaler.Name,
            viewerOot,
            visitDtos));
    }

    private static TradeLocationDto ToDto(TradeLocation l, string? primaryName, bool isOutOfTerritory) => new(
        l.Id,
        l.WholesalerBusinessId,
        l.Name,
        l.AddressLine1,
        l.AddressLine2,
        l.Town,
        l.County,
        l.Postcode,
        l.ContactName,
        l.ContactPhone,
        l.RetailerBusinessId,
        l.PrimarySalespersonMemberId,
        primaryName,
        isOutOfTerritory,
        l.IsActive,
        l.LastVisitedAtUtc,
        l.CreatedAtUtc,
        l.UpdatedAtUtc);

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
