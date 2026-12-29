using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>The marketplace roles a member can choose.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommerceRole>))]
public enum CommerceRole
{
    Wholesaler,
    Retailer,
    Salesperson,
    Customer
}

public sealed record BusinessProfileDto(
    Guid Id, string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode,
    bool IsComplete, IReadOnlyList<string> MissingFields, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    string? Phone = null);

public sealed record BusinessChangeDto(
    Guid Id, DateTimeOffset ChangedAtUtc, string ChangedFields, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2,
    string Place, string? Postcode, bool IsComplete);

public sealed record CommerceProfileDto(
    IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole, bool NeedsBusinessProfile,
    BusinessProfileDto? Business, Guid? MemberId = null);

public sealed record BusinessProfileInput(
    string? Name, string? ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string? AddressLine1, string? AddressLine2, string? Place, string? Postcode, string? Phone);

/// <summary>How a salesperson's request to represent a wholesaler stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AffiliationStatus>))]
public enum AffiliationStatus
{
    Pending,
    Accepted,
    Declined,
    Ended
}

public sealed record WholesalerDirectoryItemDto(
    Guid BusinessId, string Name, string Place, Guid? AffiliationId, AffiliationStatus? AffiliationStatus);

public sealed record WholesalerSearchDto(IReadOnlyList<WholesalerDirectoryItemDto> Wholesalers, bool HasMore);

public sealed record SalespersonAffiliationDto(
    Guid Id, Guid BusinessId, string BusinessName, string Place, AffiliationStatus Status, string? Note,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);

public sealed record SalespersonAffiliationsDto(
    IReadOnlyList<SalespersonAffiliationDto> Active, IReadOnlyList<SalespersonAffiliationDto> Pending)
{
    public bool MoreActive { get; init; }
    public bool MorePending { get; init; }
}

public sealed record WholesalerAffiliationDto(
    Guid Id, Guid SalespersonMemberId, string? SalespersonName, AffiliationStatus Status, string? Note,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? DecidedAtUtc);

public sealed record WholesalerAffiliationsDto(
    Guid? BusinessId, string? BusinessName, bool IsBusinessComplete,
    IReadOnlyList<WholesalerAffiliationDto> Pending, IReadOnlyList<WholesalerAffiliationDto> Active)
{
    public bool MoreActive { get; init; }
    public bool MorePending { get; init; }
}
