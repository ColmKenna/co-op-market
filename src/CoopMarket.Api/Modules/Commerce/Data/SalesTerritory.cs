namespace CoopMarket.Api.Modules.Commerce.Data;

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
