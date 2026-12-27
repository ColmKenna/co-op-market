namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Records each saved change to a business profile, with the time and a snapshot of the saved values.</summary>
internal sealed class BusinessChange
{
    public const int ChangedFieldsMaxLength = 300;

    public Guid Id { get; init; }
    public Guid BusinessId { get; init; }
    public Guid ChangedByMemberId { get; init; }
    public required DateTimeOffset ChangedAtUtc { get; init; }
    public string ChangedFields { get; init; } = "";
    public string Name { get; init; } = "";
    public string ContactEmail { get; init; } = "";
    public string? Phone { get; init; }
    public bool IsNotVatRegistered { get; init; }
    public string? VatNumber { get; init; }
    public string AddressLine1 { get; init; } = "";
    public string? AddressLine2 { get; init; }
    public string Place { get; init; } = "";
    public string? Postcode { get; init; }
    public bool IsComplete { get; init; }
}
