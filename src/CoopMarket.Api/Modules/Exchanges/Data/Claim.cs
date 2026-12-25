using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>What went wrong with a lent item. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimKind>))]
public enum ClaimKind
{
    /// <summary>It is broken, or part of it is missing.</summary>
    Damaged = 0,

    Lost = 1,

    /// <summary>The loan is overdue, and the borrower still has it.</summary>
    NotReturned = 2
}

/// <summary>How a claim stands. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimStatus>))]
public enum ClaimStatus
{
    /// <summary>The borrower hasn't answered.</summary>
    Waiting = 0,

    /// <summary>The borrower disagrees. They can still accept.</summary>
    Disputed = 1,

    /// <summary>The borrower accepted what the owner asked for.</summary>
    Settled = 2,

    /// <summary>The owner took it back.</summary>
    Withdrawn = 3
}

/// <summary>The owner of a lent item says that it came back damaged, or not at all, and what would put that right.</summary>
internal sealed class Claim
{
    public const int WantedMaxLength = 500;

    /// <summary>How long after the return an owner can say that something is damaged.</summary>
    public static readonly TimeSpan DamageWindow = TimeSpan.FromDays(14);

    /// <summary>How long the borrower has to answer.</summary>
    public static readonly TimeSpan AnswerWindow = TimeSpan.FromDays(7);

    /// <summary>Chosen by the caller, so that sending the same claim twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid ExchangeId { get; init; }
    public Exchange Exchange { get; init; } = null!;
    public required ClaimKind Kind { get; init; }
    public ClaimStatus Status { get; private set; }
    public required DateTimeOffset RaisedAtUtc { get; init; }

    /// <summary>What would put it right, in the owner's words. Once settled, it is what both agreed.</summary>
    public required string Wanted { get; set; }

    /// <summary>Changes with <see cref="Wanted" />, so that the borrower accepts only what they saw.</summary>
    public required Guid WantedId { get; set; }

    /// <summary>Null while it is open.</summary>
    public DateTimeOffset? ClosedAtUtc { get; private set; }

    /// <summary>The owner's first, and then the borrower's if they disagree.</summary>
    public List<ClaimStatement> Statements { get; init; } = [];

    /// <summary>Changes with every save, so that two answers at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    public bool IsOpen => ClosedAtUtc is null;

    /// <summary>Whether it was about something that had to be put right, and that is dealt with.</summary>
    public bool IsResolved => Status == ClaimStatus.Settled;

    public DateTimeOffset AnswerByUtc => RaisedAtUtc + AnswerWindow;

    public void Dispute() => Status = ClaimStatus.Disputed;

    public void Close(ClaimStatus status, DateTimeOffset now)
    {
        Status = status;
        ClosedAtUtc = now;
    }
}

/// <summary>What one of the two members says about a claim.</summary>
internal sealed class ClaimStatement
{
    public const int TextMaxLength = 2000;
    public const int MaxPhotos = 3;

    /// <summary>Chosen by the caller, so that sending the same statement twice makes one.</summary>
    public required Guid Id { get; init; }

    public Guid ClaimId { get; init; }
    public required Guid AuthorId { get; init; }
    public required string Text { get; init; }
    public required DateTimeOffset SentAtUtc { get; init; }

    /// <summary>Whether its author deleted their account, and what they said and sent with it.</summary>
    public bool IsDeleted { get; init; }

    public List<ClaimPhoto> Photos { get; init; } = [];
}

/// <summary>A photo for a claim, already made safe and then encrypted.</summary>
internal sealed class ClaimPhoto
{
    public required Guid Id { get; init; }
    public Guid StatementId { get; init; }
    public required int Position { get; init; }

    /// <summary>A JPEG file, encrypted for <see cref="Id" />.</summary>
    public required byte[] Content { get; init; }
}
