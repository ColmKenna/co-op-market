using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>What an administrator checked about a member.</summary>
/// <param name="IdentityAtUtc">When their identity was approved, or null.</param>
/// <param name="AddressAtUtc">When their address was approved, or null.</param>
/// <param name="HasMoved">Whether they chose another town after the address was checked.</param>
public sealed record VerificationSummaryDto(DateTimeOffset? IdentityAtUtc, DateTimeOffset? AddressAtUtc, bool HasMoved);

[JsonConverter(typeof(JsonStringEnumConverter<VerificationKind>))]
public enum VerificationKind
{
    Identity,
    Address
}

/// <summary>How evidence that a member sent stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VerificationStatus>))]
public enum VerificationStatus
{
    Pending,
    Approved,
    Rejected,
    Withdrawn,
    Expired
}

/// <param name="Reason">Why it was rejected, or null.</param>
/// <param name="HasMoved">Whether the member chose another town since, for an address.</param>
public sealed record OwnSubmissionDto(
    Guid Id, VerificationKind Kind, VerificationStatus Status, DateTimeOffset SentAtUtc, string? Reason, bool HasMoved);

/// <param name="Summary">What other members see, or null when nothing was checked.</param>
/// <param name="Latest">What the member sent last, unless they took it back, or null.</param>
public sealed record OwnVerificationDto(VerificationSummaryDto? Summary, string? Area, OwnSubmissionDto? Latest);

/// <param name="IsNewAddress">Whether an address of theirs was approved before.</param>
/// <param name="IsLate">Whether it has waited too long.</param>
public sealed record WaitingVerificationDto(
    Guid Id, string MemberName, VerificationKind Kind, string? Place, bool IsNewAddress, DateTimeOffset SentAtUtc, bool IsLate);

public sealed record VerificationQueueDto(IReadOnlyList<WaitingVerificationDto> Waiting, bool HasMore);

/// <param name="FullName">The name on their account, or null once it is decided.</param>
/// <param name="Place">The town they had chosen when they sent it, or null.</param>
/// <param name="PictureIds">None once it is decided.</param>
public sealed record VerificationDto(
    Guid Id, Guid MemberId, string? MemberName, string? FullName, VerificationKind Kind, string? Place, bool HasMoved,
    bool IsNewAddress, DateTimeOffset SentAtUtc, VerificationStatus Status, DateTimeOffset? DecidedAtUtc, string? Reason,
    IReadOnlyList<Guid> PictureIds);
