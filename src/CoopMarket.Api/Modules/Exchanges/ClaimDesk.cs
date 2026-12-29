using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Pagination;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <inheritdoc cref="IClaimDesk" />
internal sealed class ClaimDesk(ExchangesDbContext db, Claims claims, Conversations conversations, TimeProvider clock) : IClaimDesk
{
    private const int PageSize = 20;

    private static readonly ILookup<Guid, Guid> NoPhotos = Array.Empty<Guid>().ToLookup(id => id);

    public async Task<(IReadOnlyList<ClaimFile> Claims, bool HasMore)> FindAsync(
        bool isClosed, Guid? exceptMemberId, int page, CancellationToken cancellationToken)
    {
        List<Claim> found = await BuildQueueQuery(isClosed, exceptMemberId, page).ToListAsync(cancellationToken);
        return ([.. found.Take(PageSize).Select(claim => new ClaimFile(claim, Agreed: null, NoPhotos))], found.Count > PageSize);
    }

    internal IQueryable<Claim> BuildQueueQuery(bool isClosed, Guid? exceptMemberId, int page)
    {
        IQueryable<Claim> wanted = db.Claims.AsNoTracking().Include(claim => claim.Exchange.Request).Include(claim => claim.Questions);
        wanted = isClosed
            ? wanted.Where(claim => claim.ClosedAtUtc != null)
            : wanted.Where(claim => claim.ClosedAtUtc == null);
        if (exceptMemberId is { } member)
            wanted = wanted.Where(claim => claim.Exchange.Request.SharerId != member && claim.Exchange.Request.SeekerId != member);
        wanted = isClosed
            ? wanted.OrderByDescending(claim => claim.ClosedAtUtc).ThenBy(claim => claim.Id)
            : wanted.OrderBy(claim => claim.RaisedAtUtc).ThenBy(claim => claim.Id);
        return wanted.Skip((page - 1) * PageSize).Take(PageSize + 1);
    }

    public async Task<ClaimFile?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await claims.FindAsync(id, cancellationToken) is not { } claim)
            return null;

        // Few loans have any.
        if (claim.Exchange.Payment is { RefundCents: not null })
            claim.Exchange.Refunds.AddRange(
                await db.Refunds.AsNoTracking().Where(refund => refund.ExchangeId == claim.ExchangeId).ToListAsync(cancellationToken));
        return new ClaimFile(
            claim, await conversations.FindMessageAsync(claim.Exchange.AgreedId, cancellationToken),
            await claims.FindPhotoIdsAsync([claim], cancellationToken));
    }

    public Task<ClaimParties?> FindPartiesAsync(Guid id, CancellationToken cancellationToken) =>
        claims.FindPartiesAsync(id, cancellationToken);

    public Task<byte[]?> ReadPhotoAsync(Guid id, Guid photoId, CancellationToken cancellationToken) =>
        claims.ReadPhotoAsync(id, photoId, cancellationToken);

    public async Task<bool> AskAsync(Guid id, ClaimQuestion question, CancellationToken cancellationToken)
    {
        try
        {
            if (await claims.ChangeAsync(
                    id,
                    claim =>
                    {
                        if (clock.GetUtcNow() < claim.AskableAtUtc ||
                            claim.Questions.Exists(asked => asked.MemberId == question.MemberId && asked.AnsweredAtUtc is null))
                            return false;

                        claim.Step();
                        db.ClaimQuestions.Add(question);
                        claims.Alert(claim, claim.Exchange, question.MemberId, AlertKind.ClaimQuestion, isByStaff: true);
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
        return await db.ClaimQuestions.AnyAsync(asked => asked.Id == question.Id && asked.ClaimId == id, cancellationToken);
    }

    public Task<bool> DecideAsync(
        Guid id, ClaimDecision decision, string reason, int? refundCents, int steps, string accountId,
        CancellationToken cancellationToken) =>
        claims.ChangeAsync(
            id,
            claim =>
            {
                DateTimeOffset now = clock.GetUtcNow();
                if (claim.Steps != steps || now < claim.DecidableAtUtc ||
                    (refundCents is { } cents && !claim.Exchange.Refund(claim.Id, cents, now)))
                    return false;

                claim.Decide(decision, reason, accountId, now);
                claim.Exchange.OpenClaimId = null;
                claims.Alert(claim, claim.Exchange, claim.Exchange.Request.SharerId, AlertKind.ClaimDecided, isByStaff: true);
                claims.Alert(claim, claim.Exchange, claim.Exchange.Request.SeekerId, AlertKind.ClaimDecided, isByStaff: true);
                return true;
            },
            cancellationToken);
}
