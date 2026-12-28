using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Moderation.Data;

/// <summary>What a report is about. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportSubject>))]
public enum ReportSubject
{
    Listing = 0,
    Member = 1,

    /// <summary>What the other member of an exchange wrote or did there.</summary>
    Conversation = 2,

    /// <summary>What a buyer or a seller wrote about the other. Whoever reports it never learns who that was.</summary>
    Rating = 3
}

/// <summary>Why a member reports something. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportReason>))]
public enum ReportReason
{
    Unsafe = 0,
    Dishonest = 1,
    Inappropriate = 2,
    Other = 3
}

/// <summary>How soon a case needs a decision. The numbers are stored and sort the queue, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity
{
    Low = 0,
    Normal = 1,
    High = 2,
    Urgent = 3
}

/// <summary>What a moderator decided. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaseOutcome>))]
public enum CaseOutcome
{
    /// <summary>Nothing was wrong, or it was a duplicate.</summary>
    Dismissed = 0,

    ListingRemoved = 1,

    /// <summary>The member got a formal warning.</summary>
    Warned = 2,

    /// <summary>An administrator decides whether to suspend the member.</summary>
    Escalated = 3,

    RatingRemoved = 4
}

/// <summary>What an administrator decided about an escalated case. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReviewOutcome>))]
public enum ReviewOutcome
{
    NotSuspended = 0,
    Suspended = 1
}

/// <summary>Every report about the same thing, until a moderator decides on them together.</summary>
internal sealed class ModerationCase
{
    public const int NoteMaxLength = 1000;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required ReportSubject SubjectType { get; init; }

    /// <summary>The listing, the member's profile, the exchange or the rating.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>The member whose listing or behaviour was reported.</summary>
    public required Guid MemberId { get; init; }

    /// <summary>The listing's title at the first report, or which rating it is. Empty for a member, whose name is never copied.</summary>
    public required string Title { get; init; }

    /// <summary>The listing's description at the first report, because its owner can change it, or what a rating says. Otherwise null.</summary>
    public string? Description { get; init; }

    public required DateTimeOffset OpenedAtUtc { get; init; }

    /// <summary>Counted here too, so that a report changes <see cref="Version" /> and can't join a case as it closes.</summary>
    public int ReportCount { get; private set; }

    public Severity Severity { get; private set; }

    /// <summary>Whether a moderator chose the severity. Later reports then leave it alone.</summary>
    public bool IsRanked { get; private set; }

    /// <summary>Null while the case is open.</summary>
    public CaseOutcome? Outcome { get; private set; }

    /// <summary>What the moderator wrote with the decision. The member sees it when they are warned, or lose a listing or a rating.</summary>
    public string? Note { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    /// <summary>What an administrator decided, or null when none has or the case wasn't escalated.</summary>
    public ReviewOutcome? Review { get; private set; }

    /// <summary>Why the administrator didn't suspend the member. Only for the staff.</summary>
    public string? ReviewNote { get; private set; }

    /// <summary>Whether the listing or the rating still has to go. Saved with the decision, so it can't be forgotten.</summary>
    public bool MustRemoveListing { get; private set; }

    /// <summary>Changes with every save, so that two decisions at the same moment can't both count.</summary>
    public byte[] Version { get; init; } = [];

    public List<Report> Reports { get; init; } = [];
    public List<CaseEvent> Events { get; init; } = [];

    /// <summary>Whether the member was told about the decision, and may read the note.</summary>
    public bool IsKnownToMember => Outcome is CaseOutcome.ListingRemoved or CaseOutcome.RatingRemoved or CaseOutcome.Warned;

    public void Add(Report report)
    {
        Reports.Add(report);
        ReportCount++;
        Severity suggested = report.Reason == ReportReason.Unsafe ? Severity.High : Severity.Normal;
        if (!IsRanked && suggested > Severity)
            Severity = suggested;
    }

    public void Rank(Severity severity, string accountId, DateTimeOffset now)
    {
        Severity = severity;
        IsRanked = true;
        Events.Add(new CaseEvent { AccountId = accountId, AtUtc = now, Kind = CaseEventKind.Ranked, Detail = severity.ToString() });
    }

    public void Close(CaseOutcome outcome, string? note, string accountId, DateTimeOffset now)
    {
        Outcome = outcome;
        Note = note;
        ClosedAtUtc = now;
        MustRemoveListing = outcome is CaseOutcome.ListingRemoved or CaseOutcome.RatingRemoved;
        Events.Add(new CaseEvent { AccountId = accountId, AtUtc = now, Kind = CaseEventKind.Closed, Detail = outcome.ToString() });
    }

    /// <summary>Records an administrator's decision about an escalated case.</summary>
    public void Settle(ReviewOutcome review, string? note, string accountId, DateTimeOffset now)
    {
        Review = review;
        ReviewNote = note;
        Events.Add(new CaseEvent { AccountId = accountId, AtUtc = now, Kind = CaseEventKind.Reviewed, Detail = review.ToString() });
    }
}

/// <summary>What one member said was wrong.</summary>
internal sealed class Report
{
    public const int DetailsMaxLength = 1000;

    /// <summary>Chosen by the caller, so that sending the same report twice makes one.</summary>
    public required Guid Id { get; init; }

    public Guid CaseId { get; init; }
    public required Guid ReporterId { get; init; }
    public required ReportReason Reason { get; init; }
    public required string Details { get; init; }
    public required DateTimeOffset ReportedAtUtc { get; init; }
}

/// <summary>What a moderator did. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaseEventKind>))]
public enum CaseEventKind
{
    Ranked = 0,
    ConversationRead = 1,
    Closed = 2,

    /// <summary>An administrator decided whether to suspend the member.</summary>
    Reviewed = 3
}

/// <summary>One step in a case's history.</summary>
internal sealed class CaseEvent
{
    /// <summary>Numbered by the database, which keeps the order.</summary>
    public long Id { get; init; }

    public Guid CaseId { get; init; }

    /// <summary>The moderator's account. A moderator needs no profile.</summary>
    public required string AccountId { get; init; }

    public required DateTimeOffset AtUtc { get; init; }
    public required CaseEventKind Kind { get; init; }

    /// <summary>The chosen severity or outcome, or null.</summary>
    public string? Detail { get; init; }
}

/// <summary>
///     A private conversation that a moderator opened. The database never lets one be changed or deleted, so it holds
///     no name and nothing that anyone wrote.
/// </summary>
internal sealed class ConversationAccess
{
    public long Id { get; init; }
    public required Guid ConversationId { get; init; }

    /// <summary>The case that it was opened for, or the claim.</summary>
    public required Guid CaseId { get; init; }

    public required string AccountId { get; init; }
    public required DateTimeOffset AtUtc { get; init; }
}
