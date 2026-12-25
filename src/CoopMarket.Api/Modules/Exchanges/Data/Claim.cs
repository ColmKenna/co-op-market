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
    Withdrawn = 3,

    /// <summary>A moderator decided it.</summary>
    Decided = 4
}

/// <summary>What a moderator decided about a claim. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimDecision>))]
public enum ClaimDecision
{
    BorrowerResponsible = 0,
    OwnerAtFault = 1,

    /// <summary>Such as normal wear, or when there isn't enough evidence.</summary>
    Nobody = 2
}

/// <summary>The owner of a lent item says that it came back damaged, or not at all, and what would put that right.</summary>
internal sealed class Claim
{
    public const int WantedMaxLength = 500;
    public const int ReasonMaxLength = 1000;

    /// <summary>How long after the return an owner can say that something is damaged.</summary>
    public static readonly TimeSpan DamageWindow = TimeSpan.FromDays(14);

    /// <summary>How long the borrower has to answer, and either member to answer a moderator's question.</summary>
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

    /// <summary>What the moderator decided, or null.</summary>
    public ClaimDecision? Decision { get; private set; }

    /// <summary>Why, for both members to read.</summary>
    public string? Reason { get; private set; }

    /// <summary>The moderator's account. Only for the staff.</summary>
    public string? DecidedBy { get; private set; }

    /// <summary>
    ///     How often something was added or changed while it was open. A moderator decides on what they saw, so not when
    ///     more followed.
    /// </summary>
    public int Steps { get; private set; }

    /// <summary>The owner's first, then the borrower's if they disagree, and the answers to questions.</summary>
    public List<ClaimStatement> Statements { get; init; } = [];

    /// <summary>What moderators asked the two members.</summary>
    public List<ClaimQuestion> Questions { get; init; } = [];

    /// <summary>Changes with every save, so that two answers at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    public bool IsOpen => ClosedAtUtc is null;

    /// <summary>Whether it was about something that had to be put right, and that is dealt with.</summary>
    public bool IsResolved => Status is ClaimStatus.Settled or ClaimStatus.Decided;

    public DateTimeOffset AnswerByUtc => RaisedAtUtc + AnswerWindow;

    /// <summary>From when a moderator can step in: at once if the borrower disagrees, and otherwise when they had time to answer.</summary>
    public DateTimeOffset AskableAtUtc => Status == ClaimStatus.Waiting ? AnswerByUtc : RaisedAtUtc;

    /// <summary>From when a moderator can decide. They wait for an answer to each question, but not for ever.</summary>
    public DateTimeOffset DecidableAtUtc => Questions.Where(question => question.AnsweredAtUtc is null)
        .Select(question => question.AnswerByUtc).Append(AskableAtUtc).Max();

    /// <summary>Records that something was added or changed. Two changes at the same moment then can't both count.</summary>
    public void Step() => Steps++;

    public void Dispute()
    {
        Status = ClaimStatus.Disputed;
        Step();
    }

    public void Decide(ClaimDecision decision, string reason, string accountId, DateTimeOffset now)
    {
        Decision = decision;
        Reason = reason;
        DecidedBy = accountId;
        Close(ClaimStatus.Decided, now);
    }

    public void Close(ClaimStatus status, DateTimeOffset now)
    {
        Status = status;
        ClosedAtUtc = now;
    }
}

/// <summary>What a moderator wants to know from one of the two members. Both can read it, and the answer.</summary>
internal sealed class ClaimQuestion
{
    public const int TextMaxLength = 1000;

    /// <summary>Chosen by the caller, so that sending the same question twice makes one. The answer has the same ID.</summary>
    public required Guid Id { get; init; }

    public Guid ClaimId { get; init; }

    /// <summary>Who should answer.</summary>
    public required Guid MemberId { get; init; }

    public required string Text { get; init; }

    /// <summary>The moderator's account. Only for the staff.</summary>
    public required string AskedBy { get; init; }

    public required DateTimeOffset AskedAtUtc { get; init; }
    public DateTimeOffset? AnsweredAtUtc { get; set; }

    public DateTimeOffset AnswerByUtc => AskedAtUtc + Claim.AnswerWindow;
}

/// <summary>What one of the two members says about a claim.</summary>
internal sealed class ClaimStatement
{
    public const int TextMaxLength = 2000;
    public const int MaxPhotos = 3;

    /// <summary>Chosen by the caller, so that sending the same statement twice makes one. An answer has the ID of its question.</summary>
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
