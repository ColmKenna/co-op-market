using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record SaveTerritoryInput(string? Name, string? Description, string[]? Counties);

internal sealed record TerritoryDto(
    Guid Id,
    string Name,
    string? Description,
    string[] Counties,
    bool IsActive,
    int AssignedSalespersonCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? DeactivatedAtUtc);

internal sealed record TerritoriesViewDto(
    TerritoryDto[] Territories,
    string[] AvailableCounties);

/// <summary>Creates, updates, and deactivates Wholesaler-owned sales territories.</summary>
internal sealed class Territories(CommerceDbContext db, TimeProvider clock)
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

        TerritoryDto[] items = [.. rows.Select(t => ToDto(t, 0))];
        string[] counties = [.. DeliveryRegions.Counties.OrderBy(c => c, StringComparer.OrdinalIgnoreCase)];
        return Results.Ok(new TerritoriesViewDto(items, counties));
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

        return Results.Created($"/api/v1/commerce/territories/{territory.Id}", ToDto(territory, 0));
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

        territory.Name = name;
        territory.NormalizedName = normalizedName;
        territory.Description = description;
        territory.UpdatedAtUtc = clock.GetUtcNow();

        territory.Counties.RemoveAll(c => !counties.Contains(c.County, StringComparer.OrdinalIgnoreCase));
        var existing = new HashSet<string>(territory.Counties.Select(c => c.County), StringComparer.OrdinalIgnoreCase);
        foreach (string county in counties)
        {
            if (existing.Add(county))
                territory.Counties.Add(new SalesTerritoryCounty { TerritoryId = territory.Id, County = county });
        }

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException ex) when (SqlErrorChecks.IsDuplicateKey(ex))
        {
            return Results.Conflict(new { message = "A territory with that name already exists for your business." });
        }

        return Results.Ok(ToDto(territory, 0));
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
            return Results.Ok(ToDto(territory, 0));

        DateTimeOffset now = clock.GetUtcNow();
        territory.IsActive = false;
        territory.DeactivatedAtUtc = now;
        territory.UpdatedAtUtc = now;
        await db.SaveChangesAsync(token);
        return Results.Ok(ToDto(territory, 0));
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

    private static TerritoryDto ToDto(SalesTerritory t, int assignedCount) => new(
        t.Id,
        t.Name,
        t.Description,
        [.. t.Counties.Select(c => c.County).OrderBy(c => c, StringComparer.OrdinalIgnoreCase)],
        t.IsActive,
        assignedCount,
        t.CreatedAtUtc,
        t.UpdatedAtUtc,
        t.DeactivatedAtUtc);
}
