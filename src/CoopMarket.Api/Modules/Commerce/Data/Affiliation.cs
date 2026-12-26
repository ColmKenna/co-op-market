using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>How a salesperson's request to represent a wholesaler stands. Numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AffiliationStatus>))]
public enum AffiliationStatus
{
    Pending = 1,
    Accepted = 2,
    Declined = 3,
    Ended = 4
}

/// <summary>A request or active agreement allowing a salesperson to represent a wholesaler's business.</summary>
internal sealed class Affiliation
{
    public const int NoteMaxLength = 500;

    public Guid Id { get; init; }
    public Guid BusinessId { get; init; }
    public Guid WholesalerMemberId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public AffiliationStatus Status { get; set; } = AffiliationStatus.Pending;
    public string? Note { get; init; }
    public required DateTimeOffset RequestedAtUtc { get; init; }
    public DateTimeOffset? DecidedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public Guid? EndedByMemberId { get; set; }
    public byte[] Version { get; init; } = [];
}
