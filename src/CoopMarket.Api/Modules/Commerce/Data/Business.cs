namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>
///     One business profile per member, shared by the Wholesaler and Retailer roles. It has its own ID so that staff can be
///     added to a business later.
/// </summary>
internal sealed class Business
{
    public const int NameMaxLength = 120;
    public const int ContactEmailMaxLength = 254;
    public const int PhoneMaxLength = 30;
    public const int VatNumberMaxLength = 20;
    public const int AddressLineMaxLength = 120;
    public const int PostcodeMaxLength = 16;

    public Guid Id { get; init; }
    public Guid OwnerMemberId { get; init; }
    public string Name { get; set; } = "";
    public string ContactEmail { get; set; } = "";

    /// <summary>Needed only to sell to private customers, who are entitled to it before they order.</summary>
    public string? Phone { get; set; }

    public bool IsNotVatRegistered { get; set; }
    public string? VatNumber { get; set; }
    public string AddressLine1 { get; set; } = "";
    public string? AddressLine2 { get; set; }
    public string Place { get; set; } = "";
    public string? Postcode { get; set; }
    public bool IsComplete { get; set; }
    public bool IsHidden { get; set; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; set; }
    public byte[] Version { get; init; } = [];

    /// <summary>Returns the required fields that are still missing before buyers can find this business.</summary>
    public IReadOnlyList<string> MissingFields()
    {
        List<string> missing = [];
        if (string.IsNullOrWhiteSpace(Name))
            missing.Add("name");
        if (string.IsNullOrWhiteSpace(ContactEmail))
            missing.Add("contactEmail");
        if (!IsNotVatRegistered && string.IsNullOrWhiteSpace(VatNumber))
            missing.Add("vat");
        if (string.IsNullOrWhiteSpace(AddressLine1))
            missing.Add("addressLine1");
        if (string.IsNullOrWhiteSpace(Place))
            missing.Add("place");
        return missing;
    }
}
