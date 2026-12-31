using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>An account's departure state together with its present member summary, resolved in one query.</summary>
internal sealed record AccountStatus(bool IsLeaving, MemberSummary? Member);

internal sealed record GroupAuthor(string FirstName, DateOnly MemberSince)
{
    internal static GroupAuthor From(string displayName, DateTimeOffset joinedAtUtc)
    {
        string? first = displayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        bool safe = first is not null && first.All(c => char.IsLetter(c) || c is '-' or '’' or '\'');
        return new GroupAuthor(safe ? first! : "Member", Ireland.Day(joinedAtUtc));
    }
}

internal sealed class MemberProfiles(MembersDbContext db, TimeProvider timeProvider) : IMemberDirectory
{
    private readonly Dictionary<string, AccountStatus> _accountStatuses = new(StringComparer.Ordinal);

    Task<MemberSummary?> IMemberDirectory.FindAsync(Guid id, CancellationToken cancellationToken) =>
        SummariseAsync(Present().Where(member => member.Id == id), cancellationToken);

    internal async Task<Dictionary<Guid, GroupAuthor>> GroupAuthorsAsync(Guid[] ids, CancellationToken token)
    {
        if (ids.Length == 0)
            return [];
        var authors = await Present().Where(m => ids.Contains(m.Id) &&
                !db.Suspensions.Any(s => s.MemberId == m.Id && s.EndedAtUtc == null))
            .Select(m => new { m.Id, m.DisplayName, m.JoinedAtUtc }).ToListAsync(token);
        return authors.ToDictionary(m => m.Id, m => GroupAuthor.From(m.DisplayName, m.JoinedAtUtc));
    }

    Task<Dictionary<Guid, string>> IMemberDirectory.FindNamesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : Present().AsNoTracking()
                .Where(member => ids.Contains(member.Id))
                .Select(member => new { member.Id, member.DisplayName })
                .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);

    Task<Dictionary<Guid, string>> IMemberDirectory.FindAccountIdsAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : Present().AsNoTracking()
                .Where(member => ids.Contains(member.Id))
                .Select(member => new { member.Id, member.AccountId })
                .ToDictionaryAsync(member => member.Id, member => member.AccountId, cancellationToken);

    async Task<MemberSummary?> IMemberDirectory.FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        (await GetAccountStatusAsync(accountId, cancellationToken)).Member;

    /// <summary>
    ///     Whether to ask the member for their location. The answer is yes only once, and never when they have one or
    ///     can't set one because they are suspended.
    /// </summary>
    public async Task<bool> TakeAreaPromptAsync(string accountId, CancellationToken cancellationToken)
    {
        bool updated = await db.Members.Where(member => member.AccountId == accountId && !member.WasAskedForArea && member.Area == null &&
                                                        !db.Suspensions.Any(suspension => suspension.MemberId == member.Id && suspension.EndedAtUtc == null))
            .ExecuteUpdateAsync(update => update.SetProperty(member => member.WasAskedForArea, true), cancellationToken) == 1;
        if (updated)
            _accountStatuses.Remove(accountId);
        return updated;
    }

    /// <summary>Moves a member. A check of their old address then says so.</summary>
    /// <returns>The changed profile, or null when the account has none.</returns>
    public async Task<Member?> SetAreaAsync(string accountId, Area area, CancellationToken cancellationToken)
    {
        while (true)
        {
            Member? member = await db.Members.SingleOrDefaultAsync(member => member.AccountId == accountId, cancellationToken);
            if (member is null)
                return null;

            if (member.Area?.Name != area.Name)
                foreach (Verification old in await db.Verifications
                             .Where(old => old.MemberId == member.Id && old.Kind == VerificationKind.Address && !old.HasMoved)
                             .ToListAsync(cancellationToken))
                    old.HasMoved = true;
            member.Area = area;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                _accountStatuses.Remove(accountId);
                return member;
            }
            catch (DbUpdateConcurrencyException)
            {
                // An administrator decided on the address at the same moment.
                db.ChangeTracker.Clear();
            }
        }
    }

    public Task<Member?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.Id == id, cancellationToken);

    public Task<bool> IsCommunityChampionAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking()
            .Where(member => member.Id == memberId)
            .Select(member => member.IsCommunityChampion)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<bool> SetCommunityChampionAsync(Guid memberId, bool isChampion, CancellationToken cancellationToken) =>
        await db.Members.Where(member => member.Id == memberId)
            .ExecuteUpdateAsync(update => update.SetProperty(member => member.IsCommunityChampion, isChampion), cancellationToken) == 1;

    /// <summary>Returns the account's profile, creating it the first time. An existing profile doesn't change.</summary>
    public async Task<Member> GetOrCreateAsync(string accountId, string displayName, CancellationToken cancellationToken)
    {
        if (await FindByAccountAsync(accountId, cancellationToken) is { } existing)
            return existing;

        var member = new Member
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            DisplayName = displayName,
            JoinedAtUtc = timeProvider.GetUtcNow()
        };
        db.Members.Add(member);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            _accountStatuses.Remove(accountId);
            return member;
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicateIndexKey(error))
        {
            // Another request for this account created the profile first.
            db.ChangeTracker.Clear();
            _accountStatuses.Remove(accountId);
            return (await FindByAccountAsync(accountId, cancellationToken))!;
        }
    }

    /// <summary>Whether an account is being deleted, or was a moment ago. It can't change anything then.</summary>
    public async Task<bool> IsLeavingAsync(string accountId, CancellationToken cancellationToken) =>
        (await GetAccountStatusAsync(accountId, cancellationToken)).IsLeaving;

    /// <summary>Resolves departure state and present member summary in one SQL query, memoized per request.</summary>
    public async Task<AccountStatus> GetAccountStatusAsync(string accountId, CancellationToken cancellationToken)
    {
        if (_accountStatuses.TryGetValue(accountId, out AccountStatus? cached))
            return cached;

        AccountStatus status = await QueryAccountStatusAsync(accountId, cancellationToken);
        _accountStatuses[accountId] = status;
        return status;
    }

    /// <summary>Everyone but the members who are leaving. To the other modules, those are gone already.</summary>
    private IQueryable<Member> Present() => db.Members.Where(
        member => !db.Departures.Any(departure => departure.MemberId == member.Id && departure.ConfirmedAtUtc != null));

    private async Task<AccountStatus> QueryAccountStatusAsync(string accountId, CancellationToken cancellationToken)
    {
        var memberQuery = Present().AsNoTracking()
            .Where(member => member.AccountId == accountId)
            .Select(member => new
            {
                MemberId = (Guid?)member.Id,
                DisplayName = (string?)member.DisplayName,
                AreaName = member.Area != null ? member.Area.Name : null,
                AreaLatitude = member.Area != null ? (double?)member.Area.Latitude : null,
                AreaLongitude = member.Area != null ? (double?)member.Area.Longitude : null,
                IsSuspended = db.Suspensions.Any(suspension => suspension.MemberId == member.Id && suspension.EndedAtUtc == null),
                IsLeaving = false
            });

        var departureQuery = db.Departures.AsNoTracking()
            .Where(departure => departure.AccountId == accountId)
            .Select(departure => new
            {
                MemberId = (Guid?)null,
                DisplayName = (string?)null,
                AreaName = (string?)null,
                AreaLatitude = (double?)null,
                AreaLongitude = (double?)null,
                IsSuspended = false,
                IsLeaving = true
            });

        var rows = await memberQuery.Concat(departureQuery).ToListAsync(cancellationToken);

        bool isLeaving = false;
        MemberSummary? member = null;
        foreach (var row in rows)
        {
            if (row.IsLeaving)
                isLeaving = true;
            else if (row.MemberId is { } id && row.DisplayName is { } displayName)
            {
                Area? area = row.AreaName is { } name && row.AreaLatitude is { } latitude && row.AreaLongitude is { } longitude
                    ? new Area(name, latitude, longitude)
                    : null;
                member = new MemberSummary(id, displayName, area, row.IsSuspended);
            }
        }

        return new AccountStatus(isLeaving, member);
    }

    private async Task<MemberSummary?> SummariseAsync(IQueryable<Member> found, CancellationToken cancellationToken) =>
        await found.AsNoTracking()
            .Select(member => new
            {
                Member = member,
                IsSuspended = db.Suspensions.Any(suspension => suspension.MemberId == member.Id && suspension.EndedAtUtc == null)
            })
            .SingleOrDefaultAsync(cancellationToken) is { Member: var member, IsSuspended: var isSuspended }
            ? new MemberSummary(member.Id, member.DisplayName, member.Area, isSuspended)
            : null;

    private Task<Member?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.AccountId == accountId, cancellationToken);
}
