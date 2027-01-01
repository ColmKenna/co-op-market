namespace CoopMarket.Web.Services;

public sealed record SaveTerritoryInput(string Name, string? Description, string[] Counties);

public sealed record TerritoryDto(
    Guid Id,
    string Name,
    string? Description,
    string[] Counties,
    bool IsActive,
    int AssignedSalespersonCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? DeactivatedAtUtc);

public sealed record TerritoriesViewDto(
    TerritoryDto[] Territories,
    string[] AvailableCounties);
