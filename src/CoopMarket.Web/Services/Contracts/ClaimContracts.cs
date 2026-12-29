using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <summary>What went wrong with a lent item.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimKind>))]
public enum ClaimKind
{
    Damaged,
    Lost,
    NotReturned
}

/// <summary>How a claim stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimStatus>))]
public enum ClaimStatus
{
    Waiting,
    Disputed,
    Settled,
    Withdrawn,
    Decided
}

/// <summary>What a moderator decided about a claim.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimDecision>))]
public enum ClaimDecision
{
    BorrowerResponsible,
    OwnerAtFault,
    Nobody
}

/// <summary>Which of the two members of a claim.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimParty>))]
public enum ClaimParty
{
    Owner,
    Borrower
}

/// <summary>What a moderator asked one of the two members.</summary>
/// <param name="IsForYou">Whether the member should answer it. Otherwise the other one should.</param>
/// <param name="Answer">Null until it is answered.</param>
public sealed record ClaimQuestionDto(
    Guid Id, bool IsForYou, string Text, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc, ClaimStatementDto? Answer);

/// <param name="IsYours">Whether the member wrote it.</param>
/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
public sealed record ClaimStatementDto(
    bool IsYours, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="ExchangeId">The loan that it is about, which shares its ID with the request.</param>
/// <param name="IsYours">Whether the member raised it. Otherwise they borrowed the item.</param>
/// <param name="MemberName">The other member, or null when they left.</param>
/// <param name="AnswerByUtc">Until when the borrower can answer before moderators decide.</param>
/// <param name="Wanted">What would put it right. Empty when the owner left before it was settled.</param>
/// <param name="WantedId">To accept it by.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Questions">Oldest first.</param>
/// <param name="Decision">What a moderator decided, or null.</param>
/// <param name="Reason">Why.</param>
/// <param name="ContactEmail">Where the member can object to the decision, or null.</param>
public sealed record ClaimDto(
    Guid Id, Guid ExchangeId, string ListingTitle, bool IsYours, string? MemberName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset AnswerByUtc, string Wanted, Guid WantedId, DateTimeOffset? ClosedAtUtc,
    IReadOnlyList<ClaimStatementDto> Statements, IReadOnlyList<ClaimQuestionDto>? Questions = null, ClaimDecision? Decision = null,
    string? Reason = null, string? ContactEmail = null)
{
    public bool IsOpen => ClosedAtUtc is null;
}

/// <param name="OwnerName">Who raised it, or null when they left.</param>
/// <param name="BorrowerName">Who borrowed the item, or null when they left.</param>
/// <param name="DecidableAtUtc">From when a moderator can decide.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
public sealed record ClaimCaseSummaryDto(
    Guid Id, string ListingTitle, string? OwnerName, string? BorrowerName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset DecidableAtUtc, DateTimeOffset? ClosedAtUtc, ClaimDecision? Decision)
{
    public string Owner => OwnerName ?? "A former member";
    public string Borrower => BorrowerName ?? "A former member";

    public string Name(ClaimParty party) => party == ClaimParty.Owner ? Owner : Borrower;
}

public sealed record ClaimQueueDto(IReadOnlyList<ClaimCaseSummaryDto> Claims, bool HasMore);

/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
public sealed record ClaimCaseStatementDto(
    ClaimParty By, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="AskedBy">The moderator's account.</param>
/// <param name="Answer">Null until it is answered.</param>
public sealed record ClaimCaseQuestionDto(
    ClaimParty Of, string Text, string AskedBy, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc, ClaimCaseStatementDto? Answer);

/// <param name="ReturnBy">The return date that the members agreed first.</param>
/// <param name="DueOn">The last day of the loan, with any extensions.</param>
/// <param name="AmountCents">The money that the members agreed, in euro cents, or null.</param>
/// <param name="Payment">What became of that money, or null.</param>
public sealed record ClaimLoanDto(
    ExchangeStatus Status, string? InReturn, DateOnly? ReturnBy, DateTimeOffset? AgreedAtUtc, DateTimeOffset? HandedOverAtUtc,
    DateOnly? DueOn, DateTimeOffset? ReturnedAtUtc, int? AmountCents = null, SharingPaymentDto? Payment = null);

public sealed record ClaimReadingDto(string AccountId, DateTimeOffset AtUtc);

/// <summary>Everything a moderator sees of a claim.</summary>
/// <param name="AskableAtUtc">From when a moderator can ask questions.</param>
/// <param name="Steps">How much happened so far. It goes back with the decision, so that nothing new goes unread.</param>
/// <param name="Reason">Why a moderator decided so, or null.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Readings">Who opened the conversation because of this claim.</param>
public sealed record ClaimCaseDto(
    ClaimCaseSummaryDto Claim, Guid OwnerId, Guid BorrowerId, string Wanted, DateTimeOffset AskableAtUtc, int Steps,
    string? Reason, string? DecidedBy, ClaimLoanDto Loan, IReadOnlyList<ClaimCaseStatementDto> Statements,
    IReadOnlyList<ClaimCaseQuestionDto> Questions, IReadOnlyList<ClaimReadingDto> Readings);
