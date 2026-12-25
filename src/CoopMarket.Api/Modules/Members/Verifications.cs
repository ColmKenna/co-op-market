using System.Text;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Photos;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <param name="IsNewAddress">Whether an address of theirs was approved before.</param>
internal sealed record WaitingVerification(
    Guid Id, Guid MemberId, string MemberName, VerificationKind Kind, string? Place, DateTimeOffset SentAtUtc, bool IsNewAddress);

/// <summary>Evidence of who members are or where they live, and what administrators decide about it.</summary>
internal sealed class Verifications(
    MembersDbContext db, EvidenceVault vault, AlertSender<MembersDbContext> alerts, TimeProvider clock) : IVerifications
{
    public const int PageSize = 20;

    /// <summary>After this long, a submission counts as waiting too long.</summary>
    public static readonly TimeSpan LateAfter = TimeSpan.FromDays(3);

    /// <summary>After this long without a decision, evidence is deleted.</summary>
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    private const int DuplicatePrimaryKey = 2627;
    private const int DuplicateIndexKey = 2601;

    public async Task<Dictionary<Guid, VerificationSummary>> FindAsync(
        IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
            return [];

        var approved = await (
            from verification in db.Verifications
            join member in db.Members on verification.MemberId equals member.Id
            where memberIds.Contains(member.Id) && verification.Status == VerificationStatus.Approved
            select new
            {
                verification.MemberId,
                verification.Kind,
                verification.DecidedAtUtc,
                HasMoved = verification.HasMoved || verification.Place != member.Area!.Name
            }).ToListAsync(cancellationToken);
        return approved.GroupBy(verification => verification.MemberId).ToDictionary(group => group.Key, group =>
        {
            var address = group.Where(verification => verification.Kind == VerificationKind.Address)
                .MaxBy(verification => verification.DecidedAtUtc);
            return new VerificationSummary(
                group.Where(verification => verification.Kind == VerificationKind.Identity).Max(verification => verification.DecidedAtUtc),
                address?.DecidedAtUtc, address?.HasMoved ?? false);
        });
    }

    /// <returns>The member's submission that waits for a decision, or null.</returns>
    public Task<Verification?> FindPendingAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Verifications.AsNoTracking().SingleOrDefaultAsync(
            verification => verification.MemberId == memberId && verification.Status == VerificationStatus.Pending, cancellationToken);

    /// <returns>The member's latest submission, unless they took it back, or null.</returns>
    public Task<Verification?> FindLatestAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Verifications.AsNoTracking()
            .Where(verification => verification.MemberId == memberId && verification.Status != VerificationStatus.Withdrawn)
            .OrderByDescending(verification => verification.SentAtUtc).FirstOrDefaultAsync(cancellationToken);

    /// <summary>Stores evidence until an administrator decides. Safe to repeat.</summary>
    /// <returns>Whether it is stored. It isn't while another submission waits.</returns>
    public async Task<bool> SendAsync(
        Guid id, MemberSummary member, VerificationKind kind, string fullName, IEnumerable<byte[]> pictures,
        CancellationToken cancellationToken)
    {
        var verification = new Verification
        {
            Id = id,
            MemberId = member.Id,
            Kind = kind,
            Place = member.Area?.Name,
            SentAtUtc = clock.GetUtcNow()
        };
        verification.Attach(
            vault.Lock(Encoding.UTF8.GetBytes(fullName), id),
            pictures.Select((picture, index) =>
            {
                var pictureId = Guid.NewGuid();
                return new EvidencePicture { Id = pictureId, Position = index, Content = vault.Lock(picture, pictureId) };
            }));
        db.Verifications.Add(verification);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey })
        {
            db.ChangeTracker.Clear();
            return await db.Verifications.AnyAsync(sent => sent.Id == id && sent.MemberId == member.Id, cancellationToken);
        }
    }

    /// <summary>One page of what waits for a decision, oldest first.</summary>
    /// <param name="administratorId">The administrator's own profile, if any. Their own evidence is left out.</param>
    /// <param name="page">Counted from 1.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public async Task<(IReadOnlyList<WaitingVerification> Waiting, bool HasMore)> FindWaitingAsync(
        Guid? administratorId, int page, CancellationToken cancellationToken)
    {
        List<WaitingVerification> found = await (
                from verification in db.Verifications
                join member in db.Members on verification.MemberId equals member.Id
                where verification.Status == VerificationStatus.Pending && member.Id != administratorId
                orderby verification.SentAtUtc, verification.Id
                select new WaitingVerification(
                    verification.Id, member.Id, member.DisplayName, verification.Kind, verification.Place, verification.SentAtUtc,
                    verification.Kind == VerificationKind.Address && db.Verifications.Any(
                        earlier => earlier.MemberId == member.Id && earlier.Kind == VerificationKind.Address &&
                                   earlier.Status == VerificationStatus.Approved)))
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(cancellationToken);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    public Task<Verification?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Verifications.AsNoTracking().SingleOrDefaultAsync(verification => verification.Id == id, cancellationToken);

    public Task<bool> HasApprovedAddressAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Verifications.AnyAsync(
            verification => verification.MemberId == memberId && verification.Kind == VerificationKind.Address &&
                            verification.Status == VerificationStatus.Approved,
            cancellationToken);

    /// <returns>The pictures' IDs, in the order the member sent them.</returns>
    public Task<List<Guid>> FindPictureIdsAsync(Guid id, CancellationToken cancellationToken) =>
        db.EvidencePictures.Where(picture => picture.VerificationId == id).OrderBy(picture => picture.Position)
            .Select(picture => picture.Id).ToListAsync(cancellationToken);

    /// <returns>The name on the member's account, or null when it was deleted or can't be read.</returns>
    public string? ReadFullName(Verification verification) =>
        verification.FullName is { } locked && vault.Open(locked, verification.Id) is { } name ? Encoding.UTF8.GetString(name) : null;

    /// <summary>Records for good that an administrator looks at a picture, and then reads it.</summary>
    /// <returns>The picture, or null when it was deleted or can't be read.</returns>
    public async Task<byte[]?> ViewPictureAsync(Guid id, Guid pictureId, string accountId, CancellationToken cancellationToken)
    {
        if (!await db.EvidencePictures.AnyAsync(
                picture => picture.Id == pictureId && picture.VerificationId == id, cancellationToken))
            return null;

        db.EvidenceViews.Add(new EvidenceView
        {
            VerificationId = id,
            PictureId = pictureId,
            AccountId = accountId,
            AtUtc = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(cancellationToken);
        return await db.EvidencePictures.AsNoTracking().SingleOrDefaultAsync(picture => picture.Id == pictureId, cancellationToken)
            is { } found
            ? vault.Open(found.Content, pictureId)
            : null;
    }

    /// <summary>Saves an administrator's decision, deletes the evidence and tells the member.</summary>
    /// <param name="id">The submission.</param>
    /// <param name="reason">Why it is rejected, or null to approve it.</param>
    /// <param name="accountId">The administrator's account.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>Whether the decision counts. It doesn't when the submission no longer waited.</returns>
    public Task<bool> DecideAsync(Guid id, string? reason, string accountId, CancellationToken cancellationToken) =>
        CloseAsync(
            id, reason is null ? VerificationStatus.Approved : VerificationStatus.Rejected,
            reason is null ? AlertKind.VerificationApproved : AlertKind.VerificationRejected, accountId, reason, cancellationToken);

    /// <summary>Takes a submission back for the member who sent it, and deletes the evidence.</summary>
    /// <returns>Whether it still waited.</returns>
    public Task<bool> WithdrawAsync(Guid id, CancellationToken cancellationToken) =>
        CloseAsync(id, VerificationStatus.Withdrawn, alert: null, accountId: null, reason: null, cancellationToken);

    /// <summary>Deletes evidence that nobody decided on in time, and delivers any alerts that are still waiting.</summary>
    public async Task KeepTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset cutoff = clock.GetUtcNow() - KeptFor;
        foreach (Guid id in await db.Verifications
                     .Where(verification => verification.Status == VerificationStatus.Pending && verification.SentAtUtc <= cutoff)
                     .Select(verification => verification.Id).ToListAsync(cancellationToken))
            await CloseAsync(
                id, VerificationStatus.Expired, AlertKind.VerificationExpired, accountId: null, reason: null, cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
    }

    private async Task<bool> CloseAsync(
        Guid id, VerificationStatus status, AlertKind? alert, string? accountId, string? reason, CancellationToken cancellationToken)
    {
        if (await db.Verifications.SingleOrDefaultAsync(
                waiting => waiting.Id == id && waiting.Status == VerificationStatus.Pending, cancellationToken) is not { } verification)
            return false;

        DateTimeOffset now = clock.GetUtcNow();
        verification.Close(status, now, accountId, reason);
        // Deleted by ID, without reading them, in the same transaction as the outcome.
        db.EvidencePictures.RemoveRange(
            (await FindPictureIdsAsync(id, cancellationToken)).Select(pictureId => new EvidencePicture { Id = pictureId, VerificationId = id }));
        if (alert is { } kind)
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = verification.MemberId,
                Kind = kind,
                SubjectId = verification.MemberId,
                Title = "",
                CreatedAtUtc = now
            });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone else decided, or the member took it back or moved, at the same moment.
            db.ChangeTracker.Clear();
            return false;
        }

        await alerts.DeliverAsync(cancellationToken);
        return true;
    }
}
