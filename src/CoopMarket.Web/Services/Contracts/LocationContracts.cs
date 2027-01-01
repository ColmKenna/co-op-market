namespace CoopMarket.Web.Services;

public sealed record CreateTradeLocationInput(
    string Name,
    string AddressLine1,
    string? AddressLine2,
    string Town,
    string County,
    string? Postcode,
    string? ContactName,
    string? ContactPhone,
    Guid? RetailerBusinessId = null,
    Guid? PrimarySalespersonMemberId = null);

public sealed record AssignPrimarySalespersonInput(Guid? SalespersonMemberId);

public sealed record TradeLocationDto(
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

public sealed record WholesalerLocationsViewDto(
    TradeLocationDto[] Locations,
    TerritorySalespersonOptionDto[] ActiveAffiliatedSalespeople,
    string[] AvailableCounties);

public sealed record SalespersonLocationSearchItemDto(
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

public sealed record SalespersonLocationSearchPageDto(SalespersonLocationSearchItemDto[] Items);

public sealed record AssignedLocationItemDto(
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

public sealed record TerritoryBoundaryDto(
    Guid TerritoryId,
    string TerritoryName,
    Guid WholesalerBusinessId,
    string WholesalerName,
    string[] Counties);

public sealed record MyLocationsViewDto(
    bool HasActiveAffiliation,
    AssignedLocationItemDto[] Locations,
    TerritoryBoundaryDto[] TerritoryBoundaries,
    int InsideBoundaryCount,
    int OutsideBoundaryCount);

public sealed record LogLocationVisitInput(
    DateTimeOffset? VisitedAtUtc,
    string Outcome,
    string? Notes,
    Guid? LinkedOrderId = null);

public sealed record LocationVisitDto(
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

public sealed record LocationVisitHistoryDto(
    TradeLocationDto Location,
    string WholesalerName,
    bool IsOutsidePrimaryTerritory,
    LocationVisitDto[] Visits);
