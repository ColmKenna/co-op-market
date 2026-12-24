using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>What was checked. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VerificationKind>))]
public enum VerificationKind
{
    Identity = 0,
    Address = 1
}

/// <summary>How a submission stands. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VerificationStatus>))]
public enum VerificationStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,

    /// <summary>The member took it back.</summary>
    Withdrawn = 3,

    /// <summary>Nobody decided in time.</summary>
    Expired = 4
}

/// <summary>Evidence that a member sent, and what became of it. Only the outcome is kept.</summary>
internal sealed class Verification
{
    public const int FullNameMaxLength = 200;
    public const int ReasonMaxLength = 500;
    public const int MaxPictures = 3;

    /// <summary>Chosen by the caller, so that sending the same form twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid MemberId { get; init; }
    public required VerificationKind Kind { get; init; }

    /// <summary>The town the member had chosen when they sent it, or null.</summary>
    public string? Place { get; init; }

    public required DateTimeOffset SentAtUtc { get; init; }

    /// <summary>The name on the member's account, encrypted. Null once it is decided.</summary>
    public byte[]? FullName { get; private set; }

    public VerificationStatus Status { get; private set; }

    /// <summary>When it stopped waiting.</summary>
    public DateTimeOffset? DecidedAtUtc { get; private set; }

    /// <summary>The administrator's account, or null when nobody decided.</summary>
    public string? DecidedBy { get; private set; }

    /// <summary>Why it was rejected. The member reads it.</summary>
    public string? Reason { get; private set; }

    /// <summary>Whether the member chose another town since. Only for an address.</summary>
    public bool HasMoved { get; set; }

    /// <summary>Changes with every save, so that two decisions at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    public List<EvidencePicture> Pictures { get; init; } = [];

    public void Attach(byte[] fullName, IEnumerable<EvidencePicture> pictures)
    {
        FullName = fullName;
        Pictures.AddRange(pictures);
    }

    /// <summary>Ends the wait. The pictures have to be deleted in the same save.</summary>
    public void Close(VerificationStatus status, DateTimeOffset now, string? accountId = null, string? reason = null)
    {
        Status = status;
        DecidedAtUtc = now;
        DecidedBy = accountId;
        Reason = reason;
        FullName = null;
    }
}

/// <summary>One picture of a document, encrypted. It exists only while nobody has decided.</summary>
internal sealed class EvidencePicture
{
    public required Guid Id { get; init; }
    public Guid VerificationId { get; init; }
    public int Position { get; init; }
    public byte[] Content { get; init; } = [];
}

/// <summary>
///     An administrator who looked at a picture. The database never lets one be changed or deleted, so it holds no
///     name and nothing from the evidence.
/// </summary>
internal sealed class EvidenceView
{
    public long Id { get; init; }
    public required Guid VerificationId { get; init; }
    public required Guid PictureId { get; init; }
    public required string AccountId { get; init; }
    public required DateTimeOffset AtUtc { get; init; }
}
