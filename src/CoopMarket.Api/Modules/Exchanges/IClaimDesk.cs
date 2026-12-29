using CoopMarket.Api.Modules.Exchanges.Data;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the Moderation module may see of claims, and do about them.</summary>
internal interface IClaimDesk
{
    /// <returns>One page of the open claims, oldest first, or of the closed ones, newest first.</returns>
    /// <param name="isClosed">Which of the two.</param>
    /// <param name="exceptMemberId">Whose own claims to leave out, or null.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    Task<(IReadOnlyList<ClaimFile> Claims, bool HasMore)> FindAsync(
        bool isClosed, Guid? exceptMemberId, int page, CancellationToken cancellationToken);

    Task<ClaimFile?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <returns>Who is part of a claim and whether it is still open, or null.</returns>
    Task<ClaimParties?> FindPartiesAsync(Guid id, CancellationToken cancellationToken);

    /// <returns>A JPEG file, or null.</returns>
    Task<byte[]?> ReadPhotoAsync(Guid id, Guid photoId, CancellationToken cancellationToken);

    /// <summary>Asks one of the two members something, and tells them. Safe to repeat.</summary>
    /// <returns>Whether it is asked. It can't be before the borrower had time to answer, or while that member still owes an answer.</returns>
    Task<bool> AskAsync(Guid id, ClaimQuestion question, CancellationToken cancellationToken);

    /// <summary>Closes a claim with a decision, and tells both members.</summary>
    /// <param name="id">The claim.</param>
    /// <param name="decision">Who is at fault.</param>
    /// <param name="reason">Why, for both members.</param>
    /// <param name="refundCents">How much of what the borrower paid goes back to them, or null for nothing.</param>
    /// <param name="steps">How much had happened when the moderator looked.</param>
    /// <param name="accountId">The moderator's account.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>
    ///     Whether it counts. It doesn't when it is too early, when the claim changed or closed meanwhile, or when less was
    ///     paid than should go back.
    /// </returns>
    Task<bool> DecideAsync(
        Guid id, ClaimDecision decision, string reason, int? refundCents, int steps, string accountId, CancellationToken cancellationToken);
}

/// <param name="Claim">The claim with its statements, questions, exchange and request.</param>
/// <param name="Agreed">The terms that applied, or null.</param>
/// <param name="Photos">The IDs of each statement's photos.</param>
internal sealed record ClaimFile(Claim Claim, ExchangeMessage? Agreed, ILookup<Guid, Guid> Photos)
{
    public ListingRequest Request => Claim.Exchange.Request;
}

/// <param name="Id">The claim.</param>
/// <param name="ExchangeId">The loan that it is about.</param>
/// <param name="SharerId">Who lent the item.</param>
/// <param name="SeekerId">Who borrowed it.</param>
/// <param name="IsOpen">Whether the claim is still open.</param>
/// <param name="RefundableCents">How much of what the borrower paid can still go back to them.</param>
internal sealed record ClaimParties(Guid Id, Guid ExchangeId, Guid SharerId, Guid SeekerId, bool IsOpen, int RefundableCents)
{
    public bool IsParty(Guid memberId) => memberId == SeekerId || memberId == SharerId;
}
