using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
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

/// <summary>Manages Wholesaler trade Locations and primary Salesperson assignments (including out-of-territory).</summary>
internal sealed class TradeLocations(
    CommerceDbContext db,
    IMemberDirectory members,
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
