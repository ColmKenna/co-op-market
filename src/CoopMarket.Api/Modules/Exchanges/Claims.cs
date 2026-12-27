using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Exchanges.Data;
using CoopMarket.Api.Photos;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges;

/// <summary>What owners claim about lent items that came back damaged or not at all, and how the two members settle it.</summary>
internal sealed class Claims(
    ExchangesDbContext db, ExchangeWriter exchanges, ListingUpdates listingUpdates, AlertSender<ExchangesDbContext> alerts,
    EvidenceVault vault, TimeProvider clock)
{
    /// <summary>How many years a claim is kept after it closed.</summary>
    private const int YearsKept = 6;

    /// <returns>Every claim about a loan with its statements, newest first.</returns>
    public Task<List<Claim>> FindForExchangeAsync(Guid exchangeId, CancellationToken cancellationToken) =>
        WithStatements(db.Claims.Where(claim => claim.ExchangeId == exchangeId).OrderByDescending(claim => claim.RaisedAtUtc))
            .ToListAsync(cancellationToken);

    /// <returns>The claim with its statements, exchange and request, or null.</returns>
    public Task<Claim?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        WithStatements(db.Claims.Where(claim => claim.Id == id)).Include(claim => claim.Exchange.Request)
            .SingleOrDefaultAsync(cancellationToken);

    /// <returns>Who is part of a claim and whether it is still open, or null.</returns>
    public Task<ClaimParties?> FindPartiesAsync(Guid id, CancellationToken cancellationToken) =>
        db.Claims.AsNoTracking().Where(claim => claim.Id == id)
            .Select(claim => new ClaimParties(
                claim.Id, claim.ExchangeId, claim.Exchange.Request.SharerId, claim.Exchange.Request.SeekerId,
                claim.ClosedAtUtc == null))
            .SingleOrDefaultAsync(cancellationToken);

    /// <returns>Who a moderator's question on a claim was put to, or null.</returns>
    public Task<Guid?> FindQuestionMemberIdAsync(Guid claimId, Guid questionId, CancellationToken cancellationToken) =>
        db.ClaimQuestions.AsNoTracking()
            .Where(question => question.ClaimId == claimId && question.Id == questionId)
            .Select(question => (Guid?)question.MemberId)
            .SingleOrDefaultAsync(cancellationToken);

    /// <returns>The IDs of the photos of each statement, by its ID. The photos themselves are large.</returns>
    public async Task<ILookup<Guid, Guid>> FindPhotoIdsAsync(IEnumerable<Claim> claims, CancellationToken cancellationToken)
    {
        Guid[] statements = [.. claims.SelectMany(claim => claim.Statements).Select(statement => statement.Id)];
        return (await db.ClaimPhotos.Where(photo => statements.Contains(photo.StatementId)).OrderBy(photo => photo.Position)
                .Select(photo => new { photo.StatementId, photo.Id }).ToListAsync(cancellationToken))
            .ToLookup(photo => photo.StatementId, photo => photo.Id);
    }

    /// <returns>A JPEG file, or null.</returns>
    public async Task<byte[]?> ReadPhotoAsync(Guid claimId, Guid photoId, CancellationToken cancellationToken) =>
        await db.ClaimStatements.Where(statement => statement.ClaimId == claimId)
            .SelectMany(statement => statement.Photos).Where(photo => photo.Id == photoId)
            .Select(photo => photo.Content).SingleOrDefaultAsync(cancellationToken) is { } locked
            ? vault.Open(locked, photoId)
            : null;

    /// <summary>What the owner could claim about a loan now.</summary>
    /// <param name="exchange">The loan.</param>
    /// <param name="raised">Every claim about it so far.</param>
    public IReadOnlyList<ClaimKind> FindPossible(Exchange exchange, IReadOnlyCollection<Claim> raised) =>
    [
        .. Enum.GetValues<ClaimKind>().Where(kind =>
            raised.All(claim => !claim.IsOpen && !(claim.IsResolved && claim.Kind == kind)) && Fits(exchange, kind))
    ];

    /// <summary>Whether the owner can close a loan because the item isn't coming back. That takes a claim that was dealt with.</summary>
    public static bool CanGiveUp(Exchange exchange, IEnumerable<Claim> raised) =>
        exchange is { Status: ExchangeStatus.OnLoan, OpenClaimId: null } && raised.Any(claim => claim.IsResolved);

    /// <summary>Raises a claim, and tells the borrower. Safe to repeat.</summary>
    /// <param name="claim">The claim, without statements.</param>
    /// <param name="statement">What the owner says about it.</param>
    /// <param name="photos">JPEG files.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it exists now. It doesn't when another one is open, or when it is too late or too early for one.</returns>
    public async Task<bool> RaiseAsync(
        Claim claim, ClaimStatement statement, IEnumerable<byte[]> photos, CancellationToken cancellationToken)
    {
        Attach(statement, photos);
        claim.Statements.Add(statement);
        List<Claim> raised = await db.Claims.AsNoTracking().Where(other => other.ExchangeId == claim.ExchangeId)
            .ToListAsync(cancellationToken);
        try
        {
            if (await exchanges.ChangeAsync(
                    claim.ExchangeId,
                    exchange =>
                    {
                        if (exchange.OpenClaimId is not null || !FindPossible(exchange, raised).Contains(claim.Kind))
                            return false;

                        claim.Exchange = exchange;
                        exchange.OpenClaimId = claim.Id;
                        db.Claims.Add(claim);
                        Alert(claim, exchange, exchange.Request.SeekerId, AlertKind.ClaimRaised);
                        return true;
                    },
                    cancellationToken))
                return true;
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateKey(error))
        {
            db.ChangeTracker.Clear();
        }

        // The same form may have been sent twice.
        return raised.Exists(sent => sent.Id == claim.Id) ||
               await db.Claims.AnyAsync(sent => sent.Id == claim.Id && sent.ExchangeId == claim.ExchangeId, cancellationToken);
    }

    /// <summary>Changes what the owner asks for, and tells the borrower.</summary>
    /// <returns>Whether it was changed. It isn't once the claim closed.</returns>
    public Task<bool> AskAsync(Guid id, string wanted, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            claim =>
            {
                if (claim.Wanted == wanted)
                    return true;

                claim.Wanted = wanted;
                claim.WantedId = Guid.NewGuid();
                claim.Step();
                Alert(
                    claim, claim.Exchange, claim.Exchange.Request.SeekerId,
                    claim.Status == ClaimStatus.Waiting ? AlertKind.ClaimRaised : AlertKind.ClaimChanged);
                return true;
            },
            cancellationToken);

    /// <summary>Settles a claim, because the borrower takes responsibility and accepts what the owner asks for. Safe to repeat.</summary>
    /// <param name="id">The claim.</param>
    /// <param name="wantedId">What the borrower saw. They accept nothing else.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it is settled so. It isn't when the owner asks for something else now, or when it closed another way.</returns>
    public async Task<bool> AcceptAsync(Guid id, Guid wantedId, CancellationToken cancellationToken) =>
        await ChangeAsync(
            id,
            claim =>
            {
                if (claim.WantedId != wantedId)
                    return false;

                Close(claim, ClaimStatus.Settled);
                Alert(claim, claim.Exchange, claim.Exchange.Request.SeekerId, kind: null);
                Alert(claim, claim.Exchange, claim.Exchange.Request.SharerId, AlertKind.ClaimSettled);
                return true;
            },
            cancellationToken) ||
        await db.Claims.AnyAsync(
            claim => claim.Id == id && claim.Status == ClaimStatus.Settled && claim.WantedId == wantedId, cancellationToken);

    /// <summary>Records that the borrower disagrees, and why. Safe to repeat.</summary>
    /// <returns>Whether it is recorded. It isn't when they did so before, or when the claim closed.</returns>
    public async Task<bool> DisputeAsync(
        Guid id, ClaimStatement statement, IEnumerable<byte[]> photos, CancellationToken cancellationToken)
    {
        Attach(statement, photos);
        try
        {
            if (await ChangeAsync(
                    id,
                    claim =>
                    {
                        if (claim.Status != ClaimStatus.Waiting)
                            return false;

                        claim.Dispute();
                        claim.Statements.Add(statement);
                        db.ClaimStatements.Add(statement);
                        // A moderator's question may still wait for their answer.
                        if (!IsAsked(claim, statement.AuthorId))
                            Alert(claim, claim.Exchange, claim.Exchange.Request.SeekerId, kind: null);
                        Alert(claim, claim.Exchange, claim.Exchange.Request.SharerId, AlertKind.ClaimDisputed);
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
        return await db.ClaimStatements.AnyAsync(
            sent => sent.Id == statement.Id && sent.ClaimId == id && sent.AuthorId == statement.AuthorId, cancellationToken);
    }

    /// <summary>Closes a claim that the owner takes back, and tells the borrower. Safe to repeat.</summary>
    /// <returns>Whether it is withdrawn now. It isn't when it closed another way.</returns>
    public async Task<bool> WithdrawAsync(Guid id, CancellationToken cancellationToken) =>
        await ChangeAsync(
            id,
            claim =>
            {
                Close(claim, ClaimStatus.Withdrawn);
                Alert(claim, claim.Exchange, claim.Exchange.Request.SharerId, kind: null);
                Alert(claim, claim.Exchange, claim.Exchange.Request.SeekerId, AlertKind.ClaimWithdrawn);
                return true;
            },
            cancellationToken) ||
        await db.Claims.AnyAsync(claim => claim.Id == id && claim.Status == ClaimStatus.Withdrawn, cancellationToken);

    /// <summary>Records a member's answer to a moderator's question. Safe to repeat.</summary>
    /// <param name="id">The claim.</param>
    /// <param name="questionId">The question. Only the member it was put to can answer it.</param>
    /// <param name="memberId">Who answers.</param>
    /// <param name="text">What they say.</param>
    /// <param name="cancellationToken">Stops the change.</param>
    /// <returns>Whether it is recorded. It isn't when the claim closed first.</returns>
    public async Task<bool> AnswerAsync(
        Guid id, Guid questionId, Guid memberId, string text, CancellationToken cancellationToken) =>
        await ChangeAsync(
            id,
            claim =>
            {
                if (claim.Questions.Find(asked => asked.Id == questionId && asked.MemberId == memberId) is not { AnsweredAtUtc: null } question)
                    return false;

                DateTimeOffset now = clock.GetUtcNow();
                question.AnsweredAtUtc = now;
                claim.Step();
                db.ClaimStatements.Add(new ClaimStatement { Id = questionId, ClaimId = id, AuthorId = memberId, Text = text, SentAtUtc = now });
                // The borrower may still have to answer the claim itself.
                if (claim.Status != ClaimStatus.Waiting || memberId == claim.Exchange.Request.SharerId)
                    Alert(claim, claim.Exchange, memberId, kind: null);
                return true;
            },
            cancellationToken) ||
        await db.ClaimStatements.AnyAsync(
            sent => sent.Id == questionId && sent.ClaimId == id && sent.AuthorId == memberId, cancellationToken);

    /// <summary>Closes a loan, because its owner says that the item isn't coming back. It is then no longer offered. Safe to repeat.</summary>
    /// <returns>Whether it is closed so. It can't be before a claim about it was dealt with.</returns>
    public async Task<bool> GiveUpAsync(Guid exchangeId, CancellationToken cancellationToken)
    {
        List<Claim> raised = await db.Claims.AsNoTracking().Where(claim => claim.ExchangeId == exchangeId)
            .ToListAsync(cancellationToken);
        if (await exchanges.ChangeAsync(
                exchangeId,
                exchange =>
                {
                    if (!CanGiveUp(exchange, raised))
                        return false;

                    exchange.GiveUp(clock.GetUtcNow());
                    exchanges.Alert(exchange, exchange.Request.SharerId, kind: null);
                    exchanges.AlertOther(exchange, exchange.Request.SharerId, AlertKind.LoanGivenUp);
                    return true;
                },
                cancellationToken))
        {
            await listingUpdates.ApplyAsync(cancellationToken);
            return true;
        }

        return await db.Exchanges.AnyAsync(
            exchange => exchange.Id == exchangeId && exchange.Status == ExchangeStatus.NotReturned, cancellationToken);
    }

    /// <summary>
    ///     Deletes what a member who left said and sent about claims. What the two members agreed stays. Safe to repeat.
    /// </summary>
    public async Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
    {
        // An open claim keeps both members from leaving, unless it was raised at that very moment.
        List<Guid> open = await db.Claims
            .Where(claim => claim.ClosedAtUtc == null && claim.Exchange.Request.SharerId == memberId)
            .Select(claim => claim.Id).ToListAsync(cancellationToken);
        foreach (Guid id in open)
            await WithdrawAsync(id, cancellationToken);

        await db.ClaimPhotos.Where(photo => db.ClaimStatements.Any(
                statement => statement.Id == photo.StatementId && statement.AuthorId == memberId))
            .ExecuteDeleteAsync(cancellationToken);
        await db.ClaimStatements.Where(statement => statement.AuthorId == memberId).ExecuteUpdateAsync(
            update => update.SetProperty(statement => statement.Text, "").SetProperty(statement => statement.IsDeleted, true),
            cancellationToken);
        await db.Claims.Where(claim => claim.Exchange.Request.SharerId == memberId && claim.Status != ClaimStatus.Settled)
            .ExecuteUpdateAsync(update => update.SetProperty(claim => claim.Wanted, ""), cancellationToken);
    }

    /// <summary>Deletes claims that closed long ago, with everything in them.</summary>
    public Task DeleteOldAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset limit = clock.GetUtcNow().AddYears(-YearsKept);
        return db.Claims.Where(claim => claim.ClosedAtUtc < limit).ExecuteDeleteAsync(cancellationToken);
    }

    private bool Fits(Exchange exchange, ClaimKind kind) => kind switch
    {
        ClaimKind.Damaged => exchange.Status == ExchangeStatus.OnLoan ||
                             (exchange.Status == ExchangeStatus.Completed &&
                              exchange.ReturnedAtUtc + Claim.DamageWindow > clock.GetUtcNow()),
        ClaimKind.Lost => exchange.Status == ExchangeStatus.OnLoan,
        _ => exchange.IsOverdue(Ireland.Today(clock))
    };

    private void Attach(ClaimStatement statement, IEnumerable<byte[]> photos) =>
        statement.Photos.AddRange(photos.Select((photo, index) =>
        {
            var id = Guid.NewGuid();
            return new ClaimPhoto { Id = id, Position = index, Content = vault.Lock(photo, id) };
        }));

    private static bool IsAsked(Claim claim, Guid memberId) =>
        claim.Questions.Exists(question => question.MemberId == memberId && question.AnsweredAtUtc is null);

    private void Close(Claim claim, ClaimStatus status)
    {
        claim.Close(status, clock.GetUtcNow());
        claim.Exchange.OpenClaimId = null;
    }

    /// <summary>Tells a member something about a claim, or only settles what was urgent about it.</summary>
    /// <param name="claim">The claim.</param>
    /// <param name="exchange">The loan, with its request.</param>
    /// <param name="memberId">Who is told.</param>
    /// <param name="kind">What happened, or null.</param>
    /// <param name="isByStaff">Whether a moderator did it. Otherwise the other member did.</param>
    public void Alert(Claim claim, Exchange exchange, Guid memberId, AlertKind? kind, bool isByStaff = false) =>
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = memberId,
            Kind = kind,
            SubjectId = claim.Id,
            Title = exchange.Request.ListingTitle,
            ActorId = isByStaff ? null : exchange.Request.OtherMember(memberId),
            CreatedAtUtc = clock.GetUtcNow()
        });

    /// <summary>Saves a change to an open claim together with its alerts.</summary>
    /// <returns>Whether it was made. It isn't when the claim closed.</returns>
    public async Task<bool> ChangeAsync(Guid id, Func<Claim, bool> change, CancellationToken cancellationToken)
    {
        if (!await exchanges.TrySaveAsync(
                async () => await db.Claims.Include(claim => claim.Exchange.Request).Include(claim => claim.Questions)
                    .SingleOrDefaultAsync(claim => claim.Id == id, cancellationToken) is { IsOpen: true } claim && change(claim),
                cancellationToken))
            return false;

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }

    private static IQueryable<Claim> WithStatements(IQueryable<Claim> claims) =>
        claims.AsNoTracking().AsSplitQuery().Include(claim => claim.Statements.OrderBy(statement => statement.SentAtUtc))
            .Include(claim => claim.Questions.OrderBy(question => question.AskedAtUtc));
}
