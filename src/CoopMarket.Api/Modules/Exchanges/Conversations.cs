using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What the two members of an exchange say and agree.</summary>
internal sealed class Conversations(
    ExchangesDbContext db, IListingDirectory listings, AlertSender<ExchangesDbContext> alerts, TimeProvider clock,
    ILogger<Conversations> logger)
{
    /// <summary>The newest messages that one answer holds.</summary>
    public const int MaxMessages = 500;

    private const int DuplicatePrimaryKey = 2627;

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

    public Task<ExchangeMessage?> FindMessageAsync(Guid? id, CancellationToken cancellationToken) =>
        db.Messages.AsNoTracking().SingleOrDefaultAsync(message => message.Id == id, cancellationToken);

    /// <summary>Sends a message. If it carries terms, they replace any that were waiting for an answer.</summary>
    /// <returns>Whether it was sent. It isn't when the exchange has ended.</returns>
    public async Task<bool> SendAsync(ExchangeMessage message, CancellationToken cancellationToken)
    {
        try
        {
            if (await ChangeAsync(
                    message.ExchangeId,
                    exchange =>
                    {
                        bool isProposal = message.InReturn is not null;
                        if (isProposal)
                            exchange.ProposalId = message.Id;
                        db.Messages.Add(message);
                        Alert(exchange, message.AuthorId, isProposal ? AlertKind.TermsProposed : AlertKind.MessageReceived);
                        return true;
                    },
                    cancellationToken))
                return true;
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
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
        if (await FindAsync(id, cancellationToken) is not { IsOpen: true } exchange ||
            await FindMessageAsync(proposalId, cancellationToken) is not { } proposal ||
            proposal.ExchangeId != id || proposal.AuthorId == memberId || proposal.ReturnBy < today)
            return false;
        if (exchange.AgreedId == proposalId)
            return true; // the same click, sent twice

        bool isLent = exchange.Request.ListingKind == ListingKind.Item;
        if (isLent && !await listings.ReserveAsync(exchange.Request.ListingId, id, cancellationToken))
            return false;

        bool agreed = await ChangeAsync(
            id,
            current =>
            {
                if (current.ProposalId != proposalId)
                    return false;

                current.ProposalId = null;
                current.AgreedId = proposalId;
                current.AgreedAtUtc = clock.GetUtcNow();
                current.Status = ExchangeStatus.Agreed;
                Alert(current, memberId, AlertKind.TermsAgreed);
                return true;
            },
            cancellationToken);

        // Unless earlier terms still apply, the item is free again.
        if (!agreed && isLent && (await FindAsync(id, cancellationToken))?.Status != ExchangeStatus.Agreed)
            await listings.ReleaseAsync(exchange.Request.ListingId, id, cancellationToken);
        return agreed;
    }

    /// <summary>Ends the exchange before anything changes hands.</summary>
    /// <param name="id">The exchange.</param>
    /// <param name="memberId">Who ends it.</param>
    /// <param name="reason">Why, or null. Needed once terms are agreed.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it ended now. It doesn't when it had ended already, or when a reason is missing.</returns>
    public async Task<bool> CloseAsync(Guid id, Guid memberId, string? reason, CancellationToken cancellationToken)
    {
        bool closed = await ChangeAsync(
            id,
            exchange =>
            {
                if (exchange.Status == ExchangeStatus.Agreed && reason is null)
                    return false;

                exchange.Close(memberId, reason, clock.GetUtcNow());
                Alert(
                    exchange, memberId,
                    exchange.Status == ExchangeStatus.Cancelled ? AlertKind.ExchangeCancelled : AlertKind.ExchangeAbandoned);
                return true;
            },
            cancellationToken);
        if (closed)
            await ReleaseListingsAsync(cancellationToken);
        return closed;
    }

    /// <summary>
    ///     Offers the listings of ended exchanges to others again. A failure is only logged, because the job that runs
    ///     every minute tries again.
    /// </summary>
    public async Task ReleaseListingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var ended = await db.Exchanges.Where(exchange => exchange.MustReleaseListing)
                .Select(exchange => new { exchange.Id, exchange.Request.ListingId }).ToListAsync(cancellationToken);
            foreach (var exchange in ended)
            {
                await listings.ReleaseAsync(exchange.ListingId, exchange.Id, cancellationToken);
                await db.Exchanges.Where(released => released.Id == exchange.Id).ExecuteUpdateAsync(
                    update => update.SetProperty(released => released.MustReleaseListing, false), cancellationToken);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error, "Listings of ended exchanges are waiting to be offered again");
        }
    }

    /// <summary>Saves a change to an open exchange together with its alert.</summary>
    /// <param name="id">The exchange.</param>
    /// <param name="change">Makes the change, or returns false when it doesn't apply.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it was saved.</returns>
    private async Task<bool> ChangeAsync(Guid id, Func<Exchange, bool> change, CancellationToken cancellationToken)
    {
        Exchange? exchange = await db.Exchanges.Include(exchange => exchange.Request)
            .SingleOrDefaultAsync(exchange => exchange.Id == id, cancellationToken);
        if (exchange is not { IsOpen: true } || !change(exchange))
            return false;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The other member changed it first, so nothing was saved, not even the alert.
            db.ChangeTracker.Clear();
            return false;
        }

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <summary>Tells the other member.</summary>
    private void Alert(Exchange exchange, Guid actorId, AlertKind kind) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = exchange.Request.OtherMember(actorId),
            Kind = kind,
            SubjectId = exchange.Id,
            Title = exchange.Request.ListingTitle,
            ActorId = actorId,
            CreatedAtUtc = clock.GetUtcNow()
        });
}
