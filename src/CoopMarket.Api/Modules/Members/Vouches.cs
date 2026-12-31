using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Who vouches for whom.</summary>
internal sealed class Vouches(MembersDbContext db, AlertSender<MembersDbContext> alerts, TimeProvider clock) : IVouches
{
    /// <summary>How many a profile names. The rest are only counted.</summary>
    public const int MaxShown = 50;

    public Task<int> CountAsync(Guid memberId, CancellationToken cancellationToken) =>
        CountAsync(memberId, viewerId: null, cancellationToken);

    /// <returns>How many members vouch for this one, as the viewer sees it.</returns>
    public Task<int> CountAsync(Guid memberId, Guid? viewerId, CancellationToken cancellationToken) =>
        Visible(memberId, viewerId).CountAsync(cancellationToken);

    /// <returns>The members who vouch for this one, newest first. The viewer comes before the others.</returns>
    public Task<List<VouchResponse>> FindAsync(Guid memberId, Guid? viewerId, CancellationToken cancellationToken) =>
        (from vouch in Visible(memberId, viewerId)
            join author in db.Members on vouch.AuthorId equals author.Id
            orderby vouch.AuthorId == viewerId descending, vouch.CreatedAtUtc descending, vouch.AuthorId
            select new VouchResponse(author.Id, author.DisplayName, vouch.CreatedAtUtc, vouch.IsChampion, vouch.WithdrawnAtUtc != null))
        .Take(MaxShown).ToListAsync(cancellationToken);

    public Task<bool> ExistsAsync(Guid authorId, Guid memberId, CancellationToken cancellationToken) =>
        db.Vouches.AnyAsync(vouch => vouch.AuthorId == authorId && vouch.SubjectId == memberId, cancellationToken);

    /// <summary>Whether an administrator checked who the member is or where they live, which vouching takes.</summary>
    public Task<bool> MayVouchAsync(Guid authorId, CancellationToken cancellationToken) =>
        db.Verifications.AnyAsync(
            verification => verification.MemberId == authorId && verification.Status == VerificationStatus.Approved, cancellationToken);

    /// <summary>Vouches for another member, and tells them. Safe to repeat.</summary>
    public async Task GiveAsync(
        Guid authorId, Guid memberId, bool isChampion = false, CancellationToken cancellationToken = default)
    {
        if (await ExistsAsync(authorId, memberId, cancellationToken))
            return;

        DateTimeOffset now = clock.GetUtcNow();
        db.Vouches.Add(new Vouch { AuthorId = authorId, SubjectId = memberId, IsChampion = isChampion, CreatedAtUtc = now });
        if (!await db.Blocks.AnyAsync(block => block.BlockerId == memberId && block.BlockedId == authorId, cancellationToken))
            db.OutgoingAlerts.Add(new OutgoingAlert
            {
                MemberId = memberId,
                Kind = AlertKind.VouchReceived,
                SubjectId = memberId,
                Title = "",
                ActorId = authorId,
                CreatedAtUtc = now
            });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            // The same form was sent twice.
            db.ChangeTracker.Clear();
            return;
        }

        await alerts.DeliverAsync(cancellationToken);
    }

    /// <summary>Every vouch for a member that they can see themselves (including withdrawn Champion vouches), oldest first.</summary>
    public Task<List<Vouch>> FindAllReceivedAsync(Guid memberId, CancellationToken cancellationToken) =>
        Visible(memberId, viewerId: memberId, includeWithdrawnChampions: true).AsNoTracking().OrderBy(vouch => vouch.CreatedAtUtc).ToListAsync(cancellationToken);

    /// <summary>Safe to repeat. Leaves suspension-withdrawn Champion vouches on record.</summary>
    public Task WithdrawAsync(Guid authorId, Guid memberId, CancellationToken cancellationToken) =>
        db.Vouches.Where(vouch => vouch.AuthorId == authorId && vouch.SubjectId == memberId && vouch.WithdrawnAtUtc == null)
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>
    ///     The vouches of a suspended member are back once they are reinstated. A vouch by someone whom the member blocked is
    ///     seen only by its author, who would otherwise notice the block.
    /// </summary>
    private IQueryable<Vouch> Visible(Guid memberId, Guid? viewerId, bool includeWithdrawnChampions = false) => db.Vouches.Where(
        vouch => vouch.SubjectId == memberId &&
                 (vouch.WithdrawnAtUtc == null || (includeWithdrawnChampions && vouch.IsChampion)) &&
                 (vouch.AuthorId == viewerId ||
                  !db.Blocks.Any(block => block.BlockerId == memberId && block.BlockedId == vouch.AuthorId)) &&
                 !db.Departures.Any(departure => departure.MemberId == vouch.AuthorId && departure.ConfirmedAtUtc != null) &&
                 !db.Suspensions.Any(suspension => suspension.MemberId == vouch.AuthorId && suspension.EndedAtUtc == null));
}

/// <summary>What the member who asks may do about vouching for someone.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VouchState>))]
public enum VouchState
{
    /// <summary>Nothing: it is their own profile, they are suspended or they have no profile.</summary>
    None,

    /// <summary>They have to get verified first.</summary>
    NeedsVerification,

    Possible,

    /// <summary>They vouch already, and may withdraw it.</summary>
    Given
}

/// <param name="AuthorId">The member who vouches.</param>
/// <param name="AuthorName">Their name.</param>
/// <param name="CreatedAtUtc">Since when.</param>
/// <param name="IsChampion">Whether this is a Community Champion vouch for a newcomer.</param>
/// <param name="IsWithdrawn">Whether the Champion vouch was withdrawn due to suspension.</param>
internal sealed record VouchResponse(
    Guid AuthorId, string AuthorName, DateTimeOffset CreatedAtUtc,
    bool IsChampion = false, bool IsWithdrawn = false);

/// <param name="Count">How many members vouch.</param>
/// <param name="Shown">The first of them.</param>
/// <param name="Yours">What whoever asks may do.</param>
internal sealed record VouchesResponse(int Count, IReadOnlyList<VouchResponse> Shown, VouchState Yours);
