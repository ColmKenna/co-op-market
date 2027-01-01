using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

[JsonConverter(typeof(JsonStringEnumConverter<TerritoryAssignmentAction>))]
public enum TerritoryAssignmentAction
{
    Assigned,
    Unassigned
}

public sealed record SaveTerritoryInput(string Name, string? Description, string[] Counties);

public sealed record AssignTerritorySalespersonInput(Guid SalespersonMemberId);

public sealed record TerritoryAssignedSalespersonDto(
    Guid SalespersonMemberId,
    string SalespersonName,
    DateTimeOffset AssignedAtUtc);

public sealed record TerritorySalespersonOptionDto(
    Guid SalespersonMemberId,
    string SalespersonName);

public sealed record TerritoryAuditEntryDto(
    Guid Id,
    Guid TerritoryId,
    string TerritoryName,
    Guid SalespersonMemberId,
    string SalespersonName,
    TerritoryAssignmentAction Action,
    DateTimeOffset OccurredAtUtc);

public sealed record TerritoryDto(
    Guid Id,
    string Name,
    string? Description,
    string[] Counties,
    bool IsActive,
    int AssignedSalespersonCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? DeactivatedAtUtc,
    TerritoryAssignedSalespersonDto[]? AssignedSalespeople = null);

public sealed record TerritoriesViewDto(
    TerritoryDto[] Territories,
    string[] AvailableCounties,
    TerritorySalespersonOptionDto[]? ActiveAffiliatedSalespeople = null,
    TerritoryAuditEntryDto[]? AuditTrail = null);

public sealed record SalespersonAssignedTerritoryDto(
    Guid TerritoryId,
    string TerritoryName,
    string? Description,
    string[] Counties,
    Guid WholesalerBusinessId,
    string WholesalerName,
    DateTimeOffset AssignedAtUtc);

public sealed record SalespersonAssignedTerritoriesPageDto(SalespersonAssignedTerritoryDto[] Items);
