using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using CoopMarket.Api.Photos;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

internal sealed class ExchangesData(ExchangesDbContext db, EvidenceVault vault, TimeProvider clock)
    : IMemberDataSource
{
    private const string Deleted = "Deleted, because its author left";

    private static readonly ILookup<Guid, Guid> NoPhotos = Array.Empty<Guid>().ToLookup(id => id);

    public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        IQueryable<ListingRequest> own = db.Requests.Where(request => request.SeekerId == member.Id || request.SharerId == member.Id);
        List<ListingRequest> requests = await own.AsNoTracking().Include(request => request.Exchange!.Refunds)
            .OrderBy(request => request.CreatedAtUtc).ToListAsync(cancellationToken);
        ILookup<Guid, ExchangeMessage> messages = requests.Count == 0
            ? Enumerable.Empty<ExchangeMessage>().ToLookup(message => message.ExchangeId)
            : (await db.Messages.AsNoTracking()
                .Where(message => own.Any(request => request.Id == message.ExchangeId))
                .OrderBy(message => message.SentAtUtc).ToListAsync(cancellationToken))
            .ToLookup(message => message.ExchangeId);
        ILookup<Guid, Claim> claims = requests.Count == 0
            ? Enumerable.Empty<Claim>().ToLookup(claim => claim.ExchangeId)
            : (await db.Claims.AsNoTracking().AsSplitQuery()
                .Include(claim => claim.Statements).Include(claim => claim.Questions)
                .Where(claim => own.Any(request => request.Id == claim.ExchangeId))
                .OrderBy(claim => claim.RaisedAtUtc).ThenBy(claim => claim.Id).ToListAsync(cancellationToken))
            .ToLookup(claim => claim.ExchangeId);
        Guid[] statements = [.. claims.SelectMany(raised => raised).SelectMany(claim => claim.Statements).Select(said => said.Id)];
        ILookup<Guid, Guid> photos = statements.Length == 0
            ? NoPhotos
            : (await db.ClaimPhotos.Where(photo => statements.Contains(photo.StatementId))
                    .OrderBy(photo => photo.Position)
                    .Select(photo => new { photo.StatementId, photo.Id }).ToListAsync(cancellationToken))
                .ToLookup(photo => photo.StatementId, photo => photo.Id);
        List<Review> reviews = await db.Reviews.AsNoTracking()
            .Where(review => review.AuthorId == member.Id || review.SubjectId == member.Id)
            .OrderBy(review => review.CreatedAtUtc).ToListAsync(cancellationToken);
        PayoutAccount[] payouts = await db.PayoutAccounts.AsNoTracking().Where(account => account.MemberId == member.Id)
            .ToArrayAsync(cancellationToken);
        Guid[] memberIds = [.. requests.Select(request => request.OtherMember(member.Id))];
        Dictionary<Guid, string> titles = requests.ToDictionary(request => request.Id, request => request.ListingTitle);
        DateTimeOffset now = clock.GetUtcNow();

        return new PendingExportSections(memberIds, names =>
        [
            new ExportSection("requests", "Requests and exchanges", requests.Select(request => new
            {
                Listing = request.ListingTitle,
                Kind = request.ListingKind,
                OfferedBy = names[request.SharerId],
                AskedBy = names[request.SeekerId],
                AskedAt = request.CreatedAtUtc,
                WhatFor = request.Purpose,
                When = request.Timing,
                OpenUntil = request.ExpiresAtUtc,
                Answer = request.StatusAt(now),
                Exchange = request.Exchange is { } exchange
                    ? DescribeExchange(exchange, request, [.. messages[request.Id]], names)
                    : null,
                Messages = messages[request.Id].Select(message => DescribeMessage(message, names)).ToArray(),
                Claims = claims[request.Id].Select(claim => DescribeClaim(claim, names, photos)).ToArray()
            }).ToArray()),
            new ExportSection("reviewsWritten", "Reviews you wrote", Describe(review => review.AuthorId == member.Id, names)),
            new ExportSection("reviewsReceived", "Reviews about you", Describe(review => review.SubjectId == member.Id, names)),
            new ExportSection("payouts", "Payouts", payouts.Select(account => new
            {
                StartedAt = account.CreatedAtUtc, account.Status, StripeAccount = account.AccountId, LastFailedAt = account.FailedAtUtc
            }).ToArray())
        ]);

        object[] Describe(Func<Review, bool> which, ExportedNames names) =>
        [
            .. reviews.Where(which).Select(review => new
            {
                By = names[review.AuthorId], About = names[review.SubjectId], After = titles[review.ExchangeId], Stars = review.Rating,
                review.Comment, WrittenAt = review.CreatedAtUtc, ChangedAt = review.EditedAtUtc
            })
        ];
    }

    private static object DescribeExchange(
        Exchange exchange, ListingRequest request, IReadOnlyList<ExchangeMessage> messages, ExportedNames names) => new
    {
        exchange.Status,
        AgreedTerms = messages.FirstOrDefault(message => message.Id == exchange.AgreedId) is { } terms
            ? new { terms.InReturn, terms.ReturnBy, terms.AmountCents }
            : null,
        Payment = exchange.Payment is { } payment
            ? new
            {
                payment.GrossCents, PlatformShareCents = payment.KeptCents, NetCents = payment.ShareCents, payment.PaidAtUtc,
                PassedOnAt = payment.TransferredAtUtc,
                Refunds = exchange.Refunds.OrderBy(refund => refund.AskedAtUtc).Select(refund => new
                {
                    refund.Cents, refund.Status, StartedAt = refund.AskedAtUtc, RefundedAt = refund.RefundedAtUtc
                }).ToArray()
            }
            : null,
        AgreedAt = exchange.AgreedAtUtc,
        HandoverPlan = exchange.HandoverPlan is { } plan
            ? new { SuggestedBy = names[plan.AuthorId], How = plan.Method, plan.Day, plan.Time, plan.Place, plan.IsAgreed }
            : null,
        OwnerConfirmedHandoverAt = exchange.ConfirmedAtUtc(request.SharerId),
        OtherConfirmedHandoverAt = exchange.ConfirmedAtUtc(request.SeekerId),
        exchange.DueOn,
        MoreTimeAskedUntil = exchange.AskedDueOn,
        ReturnedAt = exchange.ReturnedAtUtc,
        EndedAt = exchange.ClosedAtUtc,
        EndedBy = exchange.ClosedById is { } closer ? names[closer] : null,
        WhyItEnded = exchange.CloseReason
    };

    /// <summary>The other member no longer sees what someone who left wrote, even while a moderator still needs it.</summary>
    private static object DescribeMessage(ExchangeMessage message, ExportedNames names) => new
    {
        From = names[message.AuthorId],
        SentAt = message.SentAtUtc,
        Text = message.IsDeleted ? "" : message.Text,
        ProposesInReturn = message.IsDeleted ? null : message.InReturn,
        ProposesAmountCents = message.IsDeleted ? null : message.AmountCents,
        ProposesReturnBy = message.IsDeleted ? null : message.ReturnBy,
        Note = message.IsDeleted ? Deleted : null
    };

    private object DescribeClaim(Claim claim, ExportedNames names, ILookup<Guid, Guid> photos) => new
    {
        What = claim.Kind,
        claim.Status,
        RaisedAt = claim.RaisedAtUtc,
        AskedFor = claim.Wanted,
        Statements = claim.Statements.OrderBy(said => said.SentAtUtc).Select(said => new
        {
            From = names[said.AuthorId],
            SentAt = said.SentAtUtc,
            said.Text,
            Note = said.IsDeleted ? Deleted : null,
            Photos = photos[said.Id].Select(id => new ExportPhoto(id, token => ReadAsync(id, token))).ToArray()
        }).ToArray(),
        QuestionsByAModerator = claim.Questions.OrderBy(question => question.AskedAtUtc).Select(question => new
        {
            To = names[question.MemberId], AskedAt = question.AskedAtUtc, question.Text, AnsweredAt = question.AnsweredAtUtc
        }).ToArray(),
        claim.Decision,
        claim.Reason,
        ClosedAt = claim.ClosedAtUtc
    };

    private async Task<byte[]?> ReadAsync(Guid photoId, CancellationToken cancellationToken) =>
        await db.ClaimPhotos.Where(photo => photo.Id == photoId).Select(photo => photo.Content)
            .SingleOrDefaultAsync(cancellationToken) is { } locked
            ? vault.Open(locked, photoId)
            : null;
}
