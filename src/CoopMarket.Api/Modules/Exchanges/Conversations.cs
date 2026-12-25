using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the two members of an exchange say and agree.</summary>
internal sealed class Conversations(
    ExchangesDbContext db, IListingDirectory listings, ExchangeWriter exchanges, ListingUpdates listingUpdates, TimeProvider clock)
    : IConversationDirectory
{
    /// <summary>The newest messages that one answer holds.</summary>
    public const int MaxMessages = 500;

    /// <returns>The exchange with its request, or null.</returns>
    public Task<Exchange?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Exchanges.AsNoTracking().Include(exchange => exchange.Request)
            .SingleOrDefaultAsync(exchange => exchange.Id == id, cancellationToken);

    /// <returns>The newest messages, oldest first.</returns>
    public async Task<List<ExchangeMessage>> FindMessagesAsync(Guid id, CancellationToken cancellationToken)
    {
        List<ExchangeMessage> messages = await db.Messages.AsNoTracking().Where(message => message.ExchangeId == id)
            .OrderByDescending(message => message.SentAtUtc).ThenBy(message => message.Id)
            .Take(MaxMessages).ToListAsync(cancellationToken);
        messages.Reverse();
        return messages;
    }

    async Task<ConversationParties?> IConversationDirectory.FindAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) is { Request: var request }
            ? new ConversationParties(id, request.SeekerId, request.SharerId, request.ListingTitle)
            : null;

    async Task<IReadOnlyList<ConversationMessage>> IConversationDirectory.ReadAsync(Guid id, CancellationToken cancellationToken) =>
    [
        .. (await FindMessagesAsync(id, cancellationToken)).Select(message => new ConversationMessage(
            message.AuthorId, message.Text, message.InReturn, message.ReturnBy, message.SentAtUtc, message is { IsDeleted: true, MustErase: false }))
    ];

    public Task<ExchangeMessage?> FindMessageAsync(Guid? id, CancellationToken cancellationToken) =>
        db.Messages.AsNoTracking().SingleOrDefaultAsync(message => message.Id == id, cancellationToken);

    /// <summary>Sends a message. If it carries terms, they replace any that were waiting for an answer.</summary>
    /// <returns>Whether it was sent. It isn't when the exchange has ended and no claim is open, or for terms once it changed hands.</returns>
    public async Task<bool> SendAsync(ExchangeMessage message, CancellationToken cancellationToken)
    {
        try
        {
            if (await exchanges.ChangeAsync(
                    message.ExchangeId,
                    exchange =>
                    {
                        bool isProposal = message.InReturn is not null;
                        if (!(isProposal ? exchange.IsBeforeHandover : exchange.CanTalk))
                            return false;
                        if (isProposal)
                            exchange.ProposalId = message.Id;
                        db.Messages.Add(message);
                        exchanges.AlertOther(exchange, message.AuthorId, isProposal ? AlertKind.TermsProposed : AlertKind.MessageReceived);
                        return true;
                    },
                    cancellationToken))
                return true;
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            db.ChangeTracker.Clear();
        }

        // The same form may have been sent twice.
        return await db.Messages.AnyAsync(
            sent => sent.Id == message.Id && sent.ExchangeId == message.ExchangeId && sent.AuthorId == message.AuthorId &&
                    sent.Text == message.Text && sent.InReturn == message.InReturn,
            cancellationToken);
    }

    /// <summary>Accepts the terms that the other member proposed. A lent item then stops being offered to anyone else.</summary>
    /// <returns>
    ///     Whether they apply now. They don't when they were replaced, are the member's own or are out of date, when the
    ///     exchange has ended, or when the item was promised to someone else.
    /// </returns>
    public async Task<bool> AgreeAsync(Guid id, Guid proposalId, Guid memberId, DateOnly today, CancellationToken cancellationToken)
    {
        if (await LoadAgreementTargetAsync(id, proposalId, memberId, today, cancellationToken) is not { } exchange)
            return false;
        if (exchange.AgreedId == proposalId)
            return true; // the same click, sent twice

        bool isLent = exchange.Request.ListingKind == ListingKind.Item;
        if (isLent && !await listings.ReserveAsync(exchange.Request.ListingId, id, cancellationToken))
            return false;

        bool agreed = await exchanges.ChangeAsync(
            id,
            current => TryApplyAgreement(current, proposalId, memberId),
            cancellationToken);

        if (!agreed && isLent)
            await ReleaseListingIfUnpromisedAsync(id, exchange.Request.ListingId, cancellationToken);
        return agreed;
    }

    /// <summary>Suggests how to hand it over, in place of any earlier plan. The other member is told each time.</summary>
    /// <returns>Whether that is the plan now. It isn't once it changed hands, or when the exchange has ended.</returns>
    public async Task<bool> PlanHandoverAsync(Guid id, HandoverPlan plan, CancellationToken cancellationToken) =>
        await exchanges.ChangeAsync(
            id,
            exchange =>
            {
                // The same form may have been sent twice.
                if (!exchange.IsBeforeHandover || exchange.HandoverPlan?.Id == plan.Id)
                    return false;

                exchange.HandoverPlan = plan;
                exchanges.AlertOther(exchange, plan.AuthorId, AlertKind.HandoverPlanned);
                return true;
            },
            cancellationToken) ||
        await db.Exchanges.AnyAsync(
            exchange => exchange.Id == id && exchange.HandoverPlan!.Id == plan.Id && exchange.HandoverPlan.AuthorId == plan.AuthorId,
            cancellationToken);

    /// <summary>Accepts the plan that the other member suggested. Safe to repeat.</summary>
    /// <returns>Whether it is agreed now. It isn't when it was replaced, or when it changed hands or ended before that.</returns>
    public async Task<bool> AcceptPlanAsync(Guid id, Guid planId, Guid memberId, CancellationToken cancellationToken) =>
        await exchanges.ChangeAsync(
            id,
            exchange =>
            {
                if (!exchange.IsBeforeHandover || exchange.HandoverPlan is not { IsAgreed: false } plan || plan.Id != planId ||
                    plan.AuthorId == memberId)
                    return false;

                plan.IsAgreed = true;
                exchanges.AlertOther(exchange, memberId, AlertKind.HandoverPlanAgreed);
                return true;
            },
            cancellationToken) ||
        await db.Exchanges.AnyAsync(
            exchange => exchange.Id == id && exchange.HandoverPlan!.Id == planId && exchange.HandoverPlan.AuthorId != memberId &&
                        exchange.HandoverPlan.IsAgreed,
            cancellationToken);

    /// <summary>Ends the exchange before anything changes hands.</summary>
    /// <param name="id">The exchange.</param>
    /// <param name="memberId">Who ends it.</param>
    /// <param name="reason">Why, or null. Needed once terms are agreed.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it ended now. It doesn't when it had ended or changed hands already, or when a reason is missing.</returns>
    public async Task<bool> CloseAsync(Guid id, Guid memberId, string? reason, CancellationToken cancellationToken)
    {
        bool closed = await exchanges.ChangeAsync(
            id,
            exchange =>
            {
                if (!exchange.IsBeforeHandover || (exchange.Status == ExchangeStatus.Agreed && reason is null))
                    return false;

                exchange.Close(memberId, reason, clock.GetUtcNow());
                exchanges.AlertOther(
                    exchange, memberId,
                    exchange.Status == ExchangeStatus.Cancelled ? AlertKind.ExchangeCancelled : AlertKind.ExchangeAbandoned);
                return true;
            },
            cancellationToken);
        if (closed)
            await listingUpdates.ApplyAsync(cancellationToken);
        return closed;
    }

    private async Task<Exchange?> LoadAgreementTargetAsync(
        Guid id, Guid proposalId, Guid memberId, DateOnly today, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken) is not { IsBeforeHandover: true } exchange)
            return null;
        if (await FindMessageAsync(proposalId, cancellationToken) is not { } proposal || !CanAcceptProposal(proposal, id, memberId, today))
            return null;

        return exchange;
    }

    private static bool CanAcceptProposal(ExchangeMessage proposal, Guid exchangeId, Guid memberId, DateOnly today) =>
        proposal.ExchangeId == exchangeId && proposal.AuthorId != memberId && !(proposal.ReturnBy < today);

    private bool TryApplyAgreement(Exchange current, Guid proposalId, Guid memberId)
    {
        if (current.ProposalId != proposalId)
            return false;

        current.Agree(proposalId, clock.GetUtcNow());
        exchanges.AlertOther(current, memberId, AlertKind.TermsAgreed);
        return true;
    }

    private async Task ReleaseListingIfUnpromisedAsync(Guid exchangeId, Guid listingId, CancellationToken cancellationToken)
    {
        // Unless earlier terms still apply, the item is free again.
        if (await FindAsync(exchangeId, cancellationToken) is not { Status: ExchangeStatus.Agreed or ExchangeStatus.OnLoan })
            await listings.ReleaseAsync(listingId, exchangeId, cancellationToken);
    }
}
