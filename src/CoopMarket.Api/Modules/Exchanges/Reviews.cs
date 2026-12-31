using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What members write about each other after an exchange or community project.</summary>
internal sealed class Reviews(
    ExchangesDbContext db, ExchangeWriter exchanges, AlertSender<ExchangesDbContext> alerts, TimeProvider clock,
    IProjectReputation? projectReviews = null) : IReputation
{
    public const int PageSize = 10;

    /// <summary>How many years a decision against a member shows on their profile.</summary>
    private const int YearsDisputesShow = 2;

    private const int DuplicatePrimaryKey = 2627;

    /// <returns>The reviews that the two members of an exchange wrote, at most one each.</returns>
    public Task<List<Review>> FindForExchangeAsync(Guid exchangeId, CancellationToken cancellationToken) =>
        db.Reviews.AsNoTracking().Where(review => review.ExchangeId == exchangeId).ToListAsync(cancellationToken);

    /// <summary>One page of the reviews about a member, newest first, including community project reviews.</summary>
    /// <param name="memberId">Who they are about.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public async Task<(IReadOnlyList<MemberReviewEntry> Reviews, bool HasMore)> FindAboutAsync(
        Guid memberId, int page, CancellationToken cancellationToken)
    {
        int skip = (page - 1) * PageSize;
        int needed = skip + PageSize + 1;

        Task<List<MemberReviewEntry>> exchangeTask = db.Reviews.AsNoTracking()
            .Where(review => review.SubjectId == memberId)
            .OrderByDescending(review => review.CreatedAtUtc).ThenBy(review => review.ExchangeId)
            .Take(needed)
            .Select(review => new MemberReviewEntry(
                review.ExchangeId, review.AuthorId, review.Rating, review.Comment,
                review.CreatedAtUtc, review.EditedAtUtc))
            .ToListAsync(cancellationToken);
        Task<IReadOnlyList<MemberReviewEntry>> projectTask = projectReviews is null
            ? Task.FromResult<IReadOnlyList<MemberReviewEntry>>([])
            : projectReviews.FindAboutAsync(memberId, needed, cancellationToken);
        await Task.WhenAll(exchangeTask, projectTask);

        List<MemberReviewEntry> combined = [.. await exchangeTask, .. await projectTask];
        List<MemberReviewEntry> ordered =
        [
            .. combined
                .OrderByDescending(review => review.CreatedAtUtc)
                .ThenBy(review => review.ContextId)
                .Skip(skip)
                .Take(PageSize + 1)
        ];
        return (ordered.Take(PageSize).ToList(), ordered.Count > PageSize);
    }

    public async Task<Dictionary<Guid, ReviewSummary>> FindAsync(
        IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
            return [];

        Task<Dictionary<Guid, ReviewTotals>> exchangeTask = db.Reviews.AsNoTracking()
            .Where(review => memberIds.Contains(review.SubjectId))
            .GroupBy(review => review.SubjectId)
            .Select(group => new
            {
                MemberId = group.Key,
                Count = group.Count(),
                Sum = group.Sum(review => (long)review.Rating)
            })
            .ToDictionaryAsync(row => row.MemberId, row => new ReviewTotals(row.Count, row.Sum), cancellationToken);
        Task<Dictionary<Guid, ReviewTotals>> projectTask = projectReviews is null
            ? Task.FromResult<Dictionary<Guid, ReviewTotals>>([])
            : projectReviews.FindTotalsAsync(memberIds, cancellationToken);
        await Task.WhenAll(exchangeTask, projectTask);

        Dictionary<Guid, ReviewTotals> totals = await exchangeTask;
        foreach ((Guid memberId, ReviewTotals projectTotals) in await projectTask)
            totals[memberId] = totals.TryGetValue(memberId, out ReviewTotals? existing)
                ? new ReviewTotals(existing.Count + projectTotals.Count, existing.Sum + projectTotals.Sum)
                : projectTotals;

        return totals.ToDictionary(
            entry => entry.Key,
            entry => new ReviewSummary(
                entry.Value.Count,
                Math.Round((double)entry.Value.Sum / entry.Value.Count, 1, MidpointRounding.AwayFromZero)));
    }

    /// <returns>Which claims moderators decided against a member lately, or null when there are none.</returns>
    public async Task<DisputeSummary?> FindDisputesAsync(Guid memberId, CancellationToken cancellationToken)
    {
        DateTimeOffset since = clock.GetUtcNow().AddYears(-YearsDisputesShow);
        List<DateTimeOffset?> decided = await db.Claims
            .Where(claim => claim.ClosedAtUtc > since &&
                            ((claim.Decision == ClaimDecision.BorrowerResponsible && claim.Exchange.Request.SeekerId == memberId) ||
                             (claim.Decision == ClaimDecision.OwnerAtFault && claim.Exchange.Request.SharerId == memberId)))
            .Select(claim => claim.ClosedAtUtc).ToListAsync(cancellationToken);
        return decided.Max() is { } latest ? new DisputeSummary(decided.Count, latest) : null;
    }

    /// <summary>Publishes a member's review of the other, or changes the one they wrote before. Safe to repeat.</summary>
    /// <param name="exchange">The exchange with its request.</param>
    /// <param name="authorId">Who writes it.</param>
    /// <param name="rating">From 1 to 5.</param>
    /// <param name="comment">What they write.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it was saved. It isn't until the exchange has ended after a handover, or while a claim is open.</returns>
    public async Task<bool> SaveAsync(
        Exchange exchange, Guid authorId, int rating, string comment, CancellationToken cancellationToken)
    {
        if (!exchange.CanReview)
            return false;
        if (await EditAsync(exchange.Id, authorId, rating, comment, cancellationToken))
            return true;

        db.Reviews.Add(new Review
        {
            ExchangeId = exchange.Id,
            AuthorId = authorId,
            SubjectId = exchange.Request.OtherMember(authorId),
            Rating = rating,
            Comment = comment,
            CreatedAtUtc = clock.GetUtcNow()
        });
        exchanges.AlertOther(exchange, authorId, AlertKind.ReviewReceived);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey })
        {
            // The same form was sent twice.
            db.ChangeTracker.Clear();
            return await EditAsync(exchange.Id, authorId, rating, comment, cancellationToken);
        }

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    /// <returns>Whether there was a review to change.</returns>
    private async Task<bool> EditAsync(
        Guid exchangeId, Guid authorId, int rating, string comment, CancellationToken cancellationToken)
    {
        Review? review = await db.Reviews.SingleOrDefaultAsync(
            review => review.ExchangeId == exchangeId && review.AuthorId == authorId, cancellationToken);
        if (review is null)
            return false;

        if (review.Rating != rating || review.Comment != comment)
        {
            review.Rating = rating;
            review.Comment = comment;
            review.EditedAtUtc = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }
}
