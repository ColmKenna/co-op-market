using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VisitOutcome>))]
internal enum VisitOutcome
{
    NoOrder = 1,
    OrderPlaced = 2,
    FollowUpRequired = 3
}

/// <summary>A field visit logged by a Salesperson against a Wholesaler's trade Location.</summary>
internal sealed class LocationVisit
{
    public const int NotesMaxLength = 2000;

    public Guid Id { get; init; }
    public Guid LocationId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public DateTimeOffset VisitedAtUtc { get; set; }
    public VisitOutcome Outcome { get; set; }
    public string? Notes { get; set; }
    public bool IsOutOfTerritory { get; init; }
    public Guid? LinkedOrderId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
