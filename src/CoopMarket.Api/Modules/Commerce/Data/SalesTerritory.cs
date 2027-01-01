using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerritoryAssignmentAction>))]
internal enum TerritoryAssignmentAction
{
    Assigned = 1,
    Unassigned = 2
}

/// <summary>A named geographical sales territory owned by a Wholesaler, composed of one or more Irish counties.</summary>
internal sealed class SalesTerritory
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;
    public const int CountyMaxLength = 50;

    public Guid Id { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? DeactivatedAtUtc { get; set; }
    public List<SalesTerritoryCounty> Counties { get; } = [];
}

/// <summary>One county included in a <see cref="SalesTerritory" />.</summary>
internal sealed class SalesTerritoryCounty
{
    public Guid TerritoryId { get; init; }
    public required string County { get; init; }
}

/// <summary>Non-exclusive assignment of an affiliated Salesperson to a Wholesaler's territory.</summary>
internal sealed class SalesTerritoryAssignment
{
    public Guid TerritoryId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid AssignedByMemberId { get; init; }
    public DateTimeOffset AssignedAtUtc { get; init; }
}

/// <summary>Immutable audit trail entry for every territory assignment or unassignment.</summary>
internal sealed class SalesTerritoryAssignmentAudit
{
    public Guid Id { get; init; }
    public Guid TerritoryId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public TerritoryAssignmentAction Action { get; init; }
    public Guid ActorMemberId { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; }
}
