namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>A customer trade Location registered under a Wholesaler account.</summary>
internal sealed class TradeLocation
{
    public const int NameMaxLength = 150;
    public const int AddressLineMaxLength = 150;
    public const int TownMaxLength = 100;
    public const int CountyMaxLength = 50;
    public const int PostcodeMaxLength = 20;
    public const int ContactNameMaxLength = 100;
    public const int ContactPhoneMaxLength = 40;

    public Guid Id { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid? RetailerBusinessId { get; set; }
    public Guid? RetailerMemberId { get; set; }
    public required string Name { get; set; }
    public required string AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public required string Town { get; set; }
    public required string County { get; set; }
    public string? Postcode { get; set; }
    public string? ContactName { get; set; }
    public string? ContactPhone { get; set; }
    public Guid? PrimarySalespersonMemberId { get; set; }
    public DateTimeOffset? PrimaryAssignedAtUtc { get; set; }
    public Guid? PrimaryAssignedByMemberId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastVisitedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>A customer trade Location self-added by an affiliated Salesperson to their active call list.</summary>
internal sealed class SalespersonLocationAssignment
{
    public Guid LocationId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public bool IsOutOfTerritory { get; init; }
    public DateTimeOffset AssignedAtUtc { get; init; }
}
