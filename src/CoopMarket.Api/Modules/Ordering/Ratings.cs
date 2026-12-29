using System.Globalization;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering.Data;
using CoopMarket.Api.Pagination;
using CoopMarket.Api.Places;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

/// <summary>What other modules may ask about ratings from orders.</summary>
internal interface IRatings
{
    /// <returns>A summary for each of these businesses in each role that was rated.</returns>
    Task<Dictionary<(Guid BusinessId, CommerceRole Role), RatingSummary>> SummarizeSellersAsync(
        IReadOnlyCollection<Guid> businessIds, CancellationToken token);

    /// <summary>One page of the ratings about a seller, the latest month first. The caller decides who may read them.</summary>
    Task<RatingPage> FindAboutSellerAsync(Guid businessId, CommerceRole role, int page, CancellationToken token);

    /// <returns>A rating that wasn't removed, for a report. Never show its author to anyone but a moderator.</returns>
    Task<ReportedRating?> FindAsync(Guid id, CancellationToken token);

    /// <summary>Removes a rating for good, as a moderator decided. Safe to repeat.</summary>
    Task TakeDownAsync(Guid id, CancellationToken token);
}

/// <param name="Average">Out of 5, to one decimal.</param>
internal sealed record RatingSummary(int Count, decimal Average);

/// <summary>A rating as everyone may see it. It leaves out the author, the order and the day.</summary>
/// <param name="Id">For reporting it.</param>
/// <param name="By">The role in which the author bought or sold.</param>
/// <param name="Month">The first day of the month in which the order completed.</param>
internal sealed record PublicRating(
    Guid Id, int Stars, string? Text, IReadOnlyList<RatingTopic> Topics, CommerceRole By, DateOnly Month);

/// <param name="Summary">Of every rating, or null when there are none.</param>
internal sealed record RatingPage(RatingSummary? Summary, IReadOnlyList<PublicRating> Ratings, bool HasMore);

/// <param name="Title">Says which rating it is, without a name.</param>
internal sealed record ReportedRating(Guid Id, Guid AuthorId, string Title, string? Text);

internal enum RatingResult
{
    /// <summary>Also the answer when the same was sent before.</summary>
    Done,
    NotFound,

    /// <summary>The order can't be rated yet, any more, or again.</summary>
    NotNow
}

/// <summary>How buyers and sellers rate each other after an order.</summary>
internal sealed class Ratings(OrderingDbContext db, ICommerceDirectory commerce, TimeProvider clock) : IRatings
{
    public const int PageSize = 10;

    private const int DuplicatePrimaryKey = 2627;
    private const int DuplicateIndexKey = 2601;

    private IQueryable<Rating> Shown => db.Ratings.AsNoTracking().Where(rating => rating.RemovedAtUtc == null);

    /// <summary>Publishes what one side of an order thinks of the other.</summary>
    /// <param name="input">Validated.</param>
    public async Task<RatingResult> SaveAsync(
        Guid orderId, Guid ratingId, Guid memberId, RatingInput input, CancellationToken token)
    {
        Guid? businessId = (await commerce.FindBusinessAsync(memberId, token))?.Id;
        Order? order = await db.Orders.AsNoTracking().Include(found => found.Steps).SingleOrDefaultAsync(
            found => found.Id == orderId && (found.BuyerId == memberId || found.BusinessId == businessId), token);
        if (order is null)
            return RatingResult.NotFound;
        bool isByBuyer = order.BuyerId == memberId;
        if (await PreviousAsync(orderId, isByBuyer, ratingId, input, token) is { } before)
            return before;
        if (order.RateUntil is not { } until || Ireland.Today(clock) > until ||
            (isByBuyer ? order.SellerLeftAtUtc : order.BuyerLeftAtUtc) is not null)
            return RatingResult.NotNow;

        DateOnly completed = Ireland.Day(order.CompletedAtUtc!.Value);
        db.Ratings.Add(new Rating
        {
            Id = ratingId, OrderId = order.Id, IsByBuyer = isByBuyer, AuthorId = memberId, BusinessId = order.BusinessId,
            SellerRole = order.SellerRole, BuyerId = order.BuyerId, BuyerRole = order.BuyerRole,
            Month = new DateOnly(completed.Year, completed.Month, 1), Stars = input.Stars!.Value, Text = input.CleanText,
            Topics = input.CleanTopics, CreatedAtUtc = clock.GetUtcNow()
        });
        return await PublishAsync(orderId, isByBuyer, ratingId, input, token);
    }

    private async Task<RatingResult> PublishAsync(
        Guid orderId, bool isByBuyer, Guid ratingId, RatingInput input, CancellationToken token)
    {
        try
        {
            await db.SaveChangesAsync(token);
            return RatingResult.Done;
        }
        catch (DbUpdateException error) when (
            error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey })
        {
            // The form was sent twice.
            db.ChangeTracker.Clear();
            return await PreviousAsync(orderId, isByBuyer, ratingId, input, token) ?? RatingResult.NotNow;
        }
    }

    private async Task<RatingResult?> PreviousAsync(
        Guid orderId, bool isByBuyer, Guid ratingId, RatingInput input, CancellationToken token)
    {
        if (await FindOwnAsync(orderId, isByBuyer, token) is not { } known)
            return null;

        return known.Id == ratingId && known.Stars == input.Stars && known.Text == input.CleanText &&
               known.Topics.SequenceEqual(input.CleanTopics)
            ? RatingResult.Done
            : RatingResult.NotNow;
    }

    /// <returns>What this side wrote about the other after an order, also when a moderator removed it since.</returns>
    public Task<Rating?> FindOwnAsync(Guid orderId, bool isByBuyer, CancellationToken token) =>
        db.Ratings.AsNoTracking().SingleOrDefaultAsync(rating => rating.OrderId == orderId && rating.IsByBuyer == isByBuyer, token);

    public async Task<Dictionary<(Guid BusinessId, CommerceRole Role), RatingSummary>> SummarizeSellersAsync(
        IReadOnlyCollection<Guid> businessIds, CancellationToken token)
    {
        if (businessIds.Count == 0)
            return [];
        var found = await Shown.Where(rating => rating.IsByBuyer && businessIds.Contains(rating.BusinessId))
            .GroupBy(rating => new { rating.BusinessId, rating.SellerRole })
            .Select(group => new { group.Key, Count = group.Count(), Average = group.Average(rating => (decimal)rating.Stars) })
            .ToArrayAsync(token);
        return found.ToDictionary(
            group => (group.Key.BusinessId, group.Key.SellerRole), group => Round(group.Count, group.Average));
    }

    public Task<RatingPage> FindAboutSellerAsync(Guid businessId, CommerceRole role, int page, CancellationToken token) =>
        FindAsync(Shown.Where(rating => rating.IsByBuyer && rating.BusinessId == businessId && rating.SellerRole == role), page, token);

    public Task<RatingPage> FindAboutBuyerAsync(Guid memberId, int page, CancellationToken token) =>
        FindAsync(AboutBuyer(memberId), page, token);

    public Task<RatingSummary?> SummarizeBuyerAsync(Guid memberId, CancellationToken token) =>
        SummarizeAsync(AboutBuyer(memberId), token);

    public async Task<ReportedRating?> FindAsync(Guid id, CancellationToken token) =>
        await Shown.SingleOrDefaultAsync(rating => rating.Id == id, token) is { } rating
            ? new ReportedRating(rating.Id, rating.AuthorId, Describe(rating), rating.Text)
            : null;

    public Task TakeDownAsync(Guid id, CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        return db.Ratings.Where(rating => rating.Id == id && rating.RemovedAtUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(rating => rating.RemovedAtUtc, now), token);
    }

    private IQueryable<Rating> AboutBuyer(Guid memberId) => Shown.Where(rating => !rating.IsByBuyer && rating.BuyerId == memberId);

    private static async Task<RatingPage> FindAsync(IQueryable<Rating> ratings, int page, CancellationToken token)
    {
        // The order within a month is random, so that it doesn't tell which rating came last.
        (IReadOnlyList<Rating> found, bool hasMore) = await ratings
            .OrderByDescending(rating => rating.Month).ThenBy(rating => rating.Id).ToOffsetPageAsync(page, PageSize, token);
        return new RatingPage(
            await SummarizeAsync(ratings, token),
            [.. found.Select(rating => new PublicRating(rating.Id, rating.Stars, rating.Text, rating.Topics, rating.AuthorRole, rating.Month))],
            hasMore);
    }

    private static async Task<RatingSummary?> SummarizeAsync(IQueryable<Rating> ratings, CancellationToken token) =>
        await ratings.GroupBy(_ => 1)
            .Select(group => new { Count = group.Count(), Average = group.Average(rating => (decimal)rating.Stars) })
            .SingleOrDefaultAsync(token) is { } summary
            ? Round(summary.Count, summary.Average)
            : null;

    private static RatingSummary Round(int count, decimal average) =>
        new(count, Math.Round(average, 1, MidpointRounding.AwayFromZero));

    private static string Describe(Rating rating) =>
        $"a rating of {rating.Stars} out of {Rating.Best} from {rating.Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}";
}
