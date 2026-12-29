using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Moderation.Data;

namespace CoopMarket.Api.Modules.Moderation;

/// <summary>Which of the two members of a claim.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimParty>))]
public enum ClaimParty
{
    Owner,
    Borrower
}

/// <param name="Of">Who should answer.</param>
/// <param name="Text">What the moderator wants to know. Both members can read it.</param>
internal sealed record ClaimQuestionRequest(ClaimParty? Of, string? Text);

/// <param name="Decision">Who is at fault.</param>
/// <param name="Reason">Why. Both members read it.</param>
/// <param name="Steps">What <see cref="ClaimCaseResponse.Steps" /> was when the moderator looked, so that nothing new goes unread.</param>
/// <param name="Refund">How much of what the borrower paid goes back to them, in euro, using a decimal point. Optional.</param>
internal sealed record ClaimDecisionRequest(ClaimDecision? Decision, string? Reason, int Steps, string? Refund = null);

/// <param name="OwnerName">Who raised it, or null when they left.</param>
/// <param name="BorrowerName">Who borrowed the item, or null when they left.</param>
/// <param name="DecidableAtUtc">From when a moderator can decide.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
/// <param name="Decision">What a moderator decided, or null.</param>
internal sealed record ClaimCaseSummaryResponse(
    Guid Id, string ListingTitle, string? OwnerName, string? BorrowerName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset DecidableAtUtc, DateTimeOffset? ClosedAtUtc, ClaimDecision? Decision)
{
    public static ClaimCaseSummaryResponse From(ClaimFile file, Dictionary<Guid, string> names) => new(
        file.Claim.Id, file.Request.ListingTitle, names.GetValueOrDefault(file.Request.SharerId),
        names.GetValueOrDefault(file.Request.SeekerId), file.Claim.Kind, file.Claim.Status, file.Claim.RaisedAtUtc,
        file.Claim.DecidableAtUtc, file.Claim.ClosedAtUtc, file.Claim.Decision);
}

internal sealed record ClaimQueueResponse(IReadOnlyList<ClaimCaseSummaryResponse> Claims, bool HasMore);

/// <param name="By">Who said it.</param>
/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
internal sealed record ClaimCaseStatementResponse(
    ClaimParty By, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="Of">Who should answer.</param>
/// <param name="AskedBy">The moderator's account.</param>
/// <param name="Answer">The answer, or null.</param>
internal sealed record ClaimCaseQuestionResponse(
    ClaimParty Of, string Text, string AskedBy, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc,
    ClaimCaseStatementResponse? Answer);

/// <summary>What the two members agreed, and what became of the loan.</summary>
/// <param name="InReturn">What the borrower gives in return, or null when that isn't known.</param>
/// <param name="ReturnBy">The return date that they agreed first.</param>
/// <param name="HandedOverAtUtc">When both had confirmed that it changed hands.</param>
/// <param name="DueOn">The last day of the loan, with any extensions.</param>
/// <param name="ReturnedAtUtc">When the owner confirmed that it is back, or null.</param>
/// <param name="AmountCents">The money that they agreed, in euro cents, or null.</param>
/// <param name="Payment">What became of that money, or null.</param>
internal sealed record ClaimLoanResponse(
    ExchangeStatus Status, string? InReturn, DateOnly? ReturnBy, DateTimeOffset? AgreedAtUtc, DateTimeOffset? HandedOverAtUtc,
    DateOnly? DueOn, DateTimeOffset? ReturnedAtUtc, int? AmountCents, PaymentResponse? Payment)
{
    public static ClaimLoanResponse From(ClaimFile file)
    {
        Exchange exchange = file.Claim.Exchange;
        DateTimeOffset? handedOver = exchange.SharerConfirmedAtUtc > exchange.SeekerConfirmedAtUtc
            ? exchange.SharerConfirmedAtUtc
            : exchange.SeekerConfirmedAtUtc;
        return new ClaimLoanResponse(
            exchange.Status, file.Agreed?.InReturn, file.Agreed?.ReturnBy, exchange.AgreedAtUtc, handedOver, exchange.DueOn,
            exchange.ReturnedAtUtc, file.Agreed?.AmountCents, PaymentResponse.From(exchange));
    }
}

/// <param name="AccountId">The moderator's account.</param>
internal sealed record ClaimReadingResponse(string AccountId, DateTimeOffset AtUtc);

/// <param name="Wanted">What would put it right, in the owner's words.</param>
/// <param name="AskableAtUtc">From when a moderator can ask questions.</param>
/// <param name="Steps">How much happened so far. Send it back with the decision.</param>
/// <param name="Reason">Why a moderator decided so, or null.</param>
/// <param name="DecidedBy">That moderator's account, or null.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Questions">Oldest first.</param>
/// <param name="Readings">Who opened the conversation because of this claim, oldest first.</param>
internal sealed record ClaimCaseResponse(
    ClaimCaseSummaryResponse Claim, Guid OwnerId, Guid BorrowerId, string Wanted, DateTimeOffset AskableAtUtc, int Steps,
    string? Reason, string? DecidedBy, ClaimLoanResponse Loan, IReadOnlyList<ClaimCaseStatementResponse> Statements,
    IReadOnlyList<ClaimCaseQuestionResponse> Questions, IReadOnlyList<ClaimReadingResponse> Readings)
{
    public static ClaimCaseResponse From(
        ClaimFile file, Dictionary<Guid, string> names, IEnumerable<ConversationAccess> readings)
    {
        Claim claim = file.Claim;
        return new ClaimCaseResponse(
            ClaimCaseSummaryResponse.From(file, names), file.Request.SharerId, file.Request.SeekerId, claim.Wanted, claim.AskableAtUtc,
            claim.Steps, claim.Reason, claim.DecidedBy, ClaimLoanResponse.From(file),
            [.. claim.Statements.Where(said => !claim.Questions.Exists(question => question.Id == said.Id)).Select(Describe)],
            [
                .. claim.Questions.Select(question => new ClaimCaseQuestionResponse(
                    Party(question.MemberId), question.Text, question.AskedBy, question.AskedAtUtc, question.AnswerByUtc,
                    claim.Statements.Find(said => said.Id == question.Id) is { } answer ? Describe(answer) : null))
            ],
            [.. readings.Select(reading => new ClaimReadingResponse(reading.AccountId, reading.AtUtc))]);

        ClaimParty Party(Guid memberId) => memberId == file.Request.SharerId ? ClaimParty.Owner : ClaimParty.Borrower;

        ClaimCaseStatementResponse Describe(ClaimStatement said) =>
            new(Party(said.AuthorId), said.Text, said.SentAtUtc, said.IsDeleted, [.. file.Photos[said.Id]]);
    }
}
