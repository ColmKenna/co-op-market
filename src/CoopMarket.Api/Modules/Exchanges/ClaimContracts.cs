using CoopMarket.Api.Modules.Exchanges.Data;

namespace CoopMarket.Api.Modules.Exchanges;

/// <param name="Wanted">What would put it right.</param>
internal sealed record WantedRequest(string? Wanted);

/// <param name="Answer">What the member says.</param>
internal sealed record AnswerToQuestionRequest(string? Answer);

/// <param name="WantedId">What the borrower saw when they accepted.</param>
internal sealed record AcceptanceRequest(Guid WantedId);

/// <param name="IsYours">Whether whoever asks wrote it.</param>
/// <param name="IsDeleted">Whether its author left, so that what they said is gone.</param>
internal sealed record ClaimStatementResponse(
    bool IsYours, string Text, DateTimeOffset SentAtUtc, bool IsDeleted, IReadOnlyList<Guid> PhotoIds);

/// <param name="Id">To answer it by. The statement that answers it follows it.</param>
/// <param name="IsForYou">Whether whoever asks should answer it. Otherwise the other member should.</param>
/// <param name="Text">What the moderator wants to know.</param>
/// <param name="AskedAtUtc">When they asked.</param>
/// <param name="AnswerByUtc">Until when a moderator waits for the answer.</param>
/// <param name="Answer">The answer, or null.</param>
internal sealed record ClaimQuestionResponse(
    Guid Id, bool IsForYou, string Text, DateTimeOffset AskedAtUtc, DateTimeOffset AnswerByUtc, ClaimStatementResponse? Answer);

/// <param name="Id">The claim.</param>
/// <param name="ExchangeId">The loan that it is about.</param>
/// <param name="ListingTitle">What was lent.</param>
/// <param name="IsYours">Whether whoever asks raised it. Otherwise they borrowed the item.</param>
/// <param name="MemberName">The other member, or null when they left or it is known already.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Status">How it stands.</param>
/// <param name="RaisedAtUtc">When it was raised.</param>
/// <param name="AnswerByUtc">Until when the borrower can answer before moderators decide.</param>
/// <param name="Wanted">What would put it right. Empty when the owner left before it was settled.</param>
/// <param name="WantedId">To accept it by.</param>
/// <param name="ClosedAtUtc">Null while it is open.</param>
/// <param name="Statements">Oldest first, without the answers to questions.</param>
/// <param name="Questions">What moderators asked, oldest first.</param>
/// <param name="Decision">What a moderator decided, or null.</param>
/// <param name="Reason">Why.</param>
/// <param name="ContactEmail">Where either member can object to the decision, or null.</param>
internal sealed record ClaimResponse(
    Guid Id, Guid ExchangeId, string ListingTitle, bool IsYours, string? MemberName, ClaimKind Kind, ClaimStatus Status,
    DateTimeOffset RaisedAtUtc, DateTimeOffset AnswerByUtc, string Wanted, Guid WantedId, DateTimeOffset? ClosedAtUtc,
    IReadOnlyList<ClaimStatementResponse> Statements, IReadOnlyList<ClaimQuestionResponse> Questions, ClaimDecision? Decision,
    string? Reason, string? ContactEmail = null)
{
    /// <param name="claim">The claim with its statements.</param>
    /// <param name="request">The request that led to the loan.</param>
    /// <param name="viewerId">Which of the two members asks.</param>
    /// <param name="memberName">The other one's name, or null.</param>
    /// <param name="photos">The IDs of each statement's photos.</param>
    public static ClaimResponse From(
        Claim claim, ListingRequest request, Guid viewerId, string? memberName, ILookup<Guid, Guid> photos)
    {
        return new ClaimResponse(
            claim.Id, claim.ExchangeId, request.ListingTitle, request.SharerId == viewerId, memberName, claim.Kind, claim.Status,
            claim.RaisedAtUtc, claim.AnswerByUtc, claim.Wanted, claim.WantedId, claim.ClosedAtUtc,
            [.. claim.Statements.Where(statement => !claim.Questions.Exists(question => question.Id == statement.Id)).Select(Describe)],
            [
                .. claim.Questions.Select(question => new ClaimQuestionResponse(
                    question.Id, question.MemberId == viewerId, question.Text, question.AskedAtUtc, question.AnswerByUtc,
                    claim.Statements.Find(statement => statement.Id == question.Id) is { } answer ? Describe(answer) : null))
            ],
            claim.Decision, claim.Reason);

        ClaimStatementResponse Describe(ClaimStatement statement) => new(
            statement.AuthorId == viewerId, statement.Text, statement.SentAtUtc, statement.IsDeleted, [.. photos[statement.Id]]);
    }
}
