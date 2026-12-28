using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record BusinessProfileInput(
    string? Name, string? ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string? AddressLine1, string? AddressLine2, string? Place, string? Postcode, string? Phone);

internal sealed record BusinessProfileSnapshot(
    Guid Id, string Name, string ContactEmail, bool IsNotVatRegistered, string? VatNumber,
    string AddressLine1, string? AddressLine2, string Place, string? Postcode,
    bool IsComplete, IReadOnlyList<string> MissingFields, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    string? Phone);

internal sealed record BusinessChangeSnapshot(
    Guid Id, DateTimeOffset ChangedAtUtc, string ChangedFields, string Name, string ContactEmail,
    bool IsNotVatRegistered, string? VatNumber, string AddressLine1, string? AddressLine2,
    string Place, string? Postcode, bool IsComplete, string? Phone);

internal sealed record CommerceProfileSnapshot(
    Guid MemberId, IReadOnlyList<CommerceRole> Roles, CommerceRole? DefaultRole, bool NeedsBusinessProfile,
    BusinessProfileSnapshot? Business);

internal sealed class CommerceSaveResult<T> where T : class
{
    private CommerceSaveResult(T? value, Dictionary<string, string[]>? errors, bool isForbidden)
    {
        Value = value;
        Errors = errors;
        IsForbidden = isForbidden;
    }

    public T? Value { get; }
    public Dictionary<string, string[]>? Errors { get; }
    public bool IsForbidden { get; }

    public static CommerceSaveResult<T> Ok(T value) => new(value, null, false);
    public static CommerceSaveResult<T> Forbidden() => new(null, null, true);
    public static CommerceSaveResult<T> Invalid(Dictionary<string, string[]> errors) => new(null, errors, false);
    public static CommerceSaveResult<T> Invalid(string field, string message) => new(null, new() { [field] = [message] }, false);
}
