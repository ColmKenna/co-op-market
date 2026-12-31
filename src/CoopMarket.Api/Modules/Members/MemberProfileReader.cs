using System.Security.Claims;
using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members;

/// <summary>Reads a member profile in at most three database round-trips.</summary>
internal sealed class MemberProfileReader(MembersDbContext db)
{
    public async Task<MemberResponse?> FindAsync(Guid id, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        string? viewerAccountId = user.FindFirstValue("sub") is { Length: > 0 } sub ? sub : null;
        IQueryable<Member> matching = viewerAccountId is null
            ? db.Members.Where(member => member.Id == id)
            : db.Members.Where(member => member.Id == id || member.AccountId == viewerAccountId);

        List<MemberRow> members = await matching.AsNoTracking()
            .Where(member => !db.Departures.Any(
                departure => departure.MemberId == member.Id && departure.ConfirmedAtUtc != null))
            .Select(member => new MemberRow(
                member.Id,
                member.AccountId,
                member.DisplayName,
                member.JoinedAtUtc,
                member.Area,
                db.Suspensions.Any(suspension => suspension.MemberId == member.Id && suspension.EndedAtUtc == null),
                member.Id == id && db.Verifications.Any(
                    verification => verification.MemberId == member.Id && verification.Status == VerificationStatus.Pending),
                member.Id != id && db.Blocks.Any(block => block.BlockerId == member.Id && block.BlockedId == id),
                member.Id != id && db.Verifications.Any(
                    verification => verification.MemberId == member.Id && verification.Status == VerificationStatus.Approved),
                member.IsCommunityChampion))
            .ToListAsync(cancellationToken);

        MemberRow? target = members.SingleOrDefault(member => member.Id == id);
        if (target is null)
            return null;

        MemberRow? viewer = viewerAccountId is null
            ? null
            : members.SingleOrDefault(member => string.Equals(member.AccountId, viewerAccountId, StringComparison.Ordinal));

        if (target.IsSuspended && !CoopMarketAuthPolicies.IsStaff(user) && viewer?.Id != id)
            return null;

        VerificationSummary? verification = await FindVerificationSummaryAsync(id, target.Area?.Name, cancellationToken);
        List<VouchRow> vouchRows = await FindVouchesAsync(id, viewer?.Id, cancellationToken);

        int vouchCount = vouchRows.Count == 0 ? 0 : vouchRows[0].TotalCount;
        List<VouchResponse> shown =
        [
            .. vouchRows
                .OrderBy(vouch => viewer is not null && vouch.AuthorId == viewer.Id ? 0 : 1)
                .ThenBy(vouch => vouch.WithdrawnAtUtc is null ? 0 : 1)
                .ThenByDescending(vouch => vouch.CreatedAtUtc)
                .ThenBy(vouch => vouch.AuthorId)
                .Select(vouch => new VouchResponse(
                    vouch.AuthorId, vouch.AuthorName, vouch.CreatedAtUtc, vouch.IsChampion, vouch.WithdrawnAtUtc is not null))
        ];
        bool isBlockedByYou = viewer?.IsBlockedByViewer ?? false;
        bool viewerIsChampion = (viewer?.IsCommunityChampion ?? false) ||
                                user.HasClaim("role", CoopMarketAuthPolicies.CommunityChampionRole);
        VouchState vouchState = DetermineVouchState(id, viewer, viewerIsChampion, isBlockedByYou, shown);

        return new MemberResponse(
            target.Id,
            target.DisplayName,
            target.JoinedAtUtc,
            target.Area?.Name,
            string.Equals(target.AccountId, viewerAccountId, StringComparison.Ordinal))
        {
            DistanceKm = DistanceKm(viewer, target),
            Verification = verification,
            IsVerificationPending = target.IsVerificationPending,
            IsSuspended = target.IsSuspended,
            CanSuspend = user.HasClaim("role", CoopMarketAuthPolicies.SysAdminRole) && viewer?.Id != id,
            IsCommunityChampion = target.IsCommunityChampion,
            CanManageChampion = user.HasClaim("role", CoopMarketAuthPolicies.SysAdminRole),
            Vouches = new VouchesResponse(vouchCount, shown, vouchState),
            IsBlockedByYou = isBlockedByYou
        };
    }

    private async Task<VerificationSummary?> FindVerificationSummaryAsync(
        Guid memberId, string? areaName, CancellationToken cancellationToken)
    {
        var approved = await db.Verifications.AsNoTracking()
            .Where(verification => verification.MemberId == memberId && verification.Status == VerificationStatus.Approved)
            .Select(verification => new
            {
                verification.Kind,
                verification.DecidedAtUtc,
                verification.HasMoved,
                verification.Place
            })
            .ToListAsync(cancellationToken);

        if (approved.Count == 0)
            return null;

        var address = approved
            .Where(verification => verification.Kind == VerificationKind.Address)
            .MaxBy(verification => verification.DecidedAtUtc);
        DateTimeOffset? identityAtUtc = approved
            .Where(verification => verification.Kind == VerificationKind.Identity)
            .Max(verification => verification.DecidedAtUtc);
        bool hasMoved = address is not null &&
                        (address.HasMoved || !string.Equals(address.Place, areaName, StringComparison.Ordinal));
        return new VerificationSummary(identityAtUtc, address?.DecidedAtUtc, hasMoved);
    }

    private Task<List<VouchRow>> FindVouchesAsync(Guid memberId, Guid? viewerId, CancellationToken cancellationToken) =>
        viewerId is { } activeViewerId
            ? db.Database.SqlQuery<VouchRow>($"""
                SELECT TOP ({Vouches.MaxShown})
                    r.[AuthorId],
                    r.[AuthorName],
                    r.[CreatedAtUtc],
                    r.[IsChampion],
                    r.[WithdrawnAtUtc],
                    (
                        SELECT COUNT(*)
                        FROM [members].[Vouches] AS vc
                        WHERE vc.[SubjectId] = {memberId}
                          AND vc.[WithdrawnAtUtc] IS NULL
                          AND (
                              vc.[AuthorId] = {activeViewerId}
                              OR NOT EXISTS (
                                  SELECT 1
                                  FROM [members].[Blocks] AS b
                                  WHERE b.[BlockerId] = {memberId} AND b.[BlockedId] = vc.[AuthorId]
                              )
                          )
                          AND NOT EXISTS (
                              SELECT 1
                              FROM [members].[Departures] AS d
                              WHERE d.[MemberId] = vc.[AuthorId] AND d.[ConfirmedAtUtc] IS NOT NULL
                          )
                          AND NOT EXISTS (
                              SELECT 1
                              FROM [members].[Suspensions] AS s
                              WHERE s.[MemberId] = vc.[AuthorId] AND s.[EndedAtUtc] IS NULL
                          )
                    ) AS [TotalCount]
                FROM (
                    SELECT
                        0 AS [Priority],
                        v.[AuthorId],
                        m.[DisplayName] AS [AuthorName],
                        v.[CreatedAtUtc],
                        v.[IsChampion],
                        v.[WithdrawnAtUtc]
                    FROM [members].[Vouches] AS v
                    INNER JOIN [members].[Members] AS m ON v.[AuthorId] = m.[Id]
                    WHERE v.[SubjectId] = {memberId}
                      AND v.[AuthorId] = {activeViewerId}
                      AND (v.[WithdrawnAtUtc] IS NULL OR v.[IsChampion] = 1)
                      AND NOT EXISTS (
                          SELECT 1
                          FROM [members].[Departures] AS d
                          WHERE d.[MemberId] = v.[AuthorId] AND d.[ConfirmedAtUtc] IS NOT NULL
                      )
                      AND NOT EXISTS (
                          SELECT 1
                          FROM [members].[Suspensions] AS s
                          WHERE s.[MemberId] = v.[AuthorId] AND s.[EndedAtUtc] IS NULL
                      )
                    UNION ALL
                    SELECT TOP ({Vouches.MaxShown})
                        1 AS [Priority],
                        v.[AuthorId],
                        m.[DisplayName] AS [AuthorName],
                        v.[CreatedAtUtc],
                        v.[IsChampion],
                        v.[WithdrawnAtUtc]
                    FROM [members].[Vouches] AS v
                    INNER JOIN [members].[Members] AS m ON v.[AuthorId] = m.[Id]
                    WHERE v.[SubjectId] = {memberId}
                      AND v.[AuthorId] <> {activeViewerId}
                      AND (v.[WithdrawnAtUtc] IS NULL OR v.[IsChampion] = 1)
                      AND NOT EXISTS (
                          SELECT 1
                          FROM [members].[Blocks] AS b
                          WHERE b.[BlockerId] = {memberId} AND b.[BlockedId] = v.[AuthorId]
                      )
                      AND NOT EXISTS (
                          SELECT 1
                          FROM [members].[Departures] AS d
                          WHERE d.[MemberId] = v.[AuthorId] AND d.[ConfirmedAtUtc] IS NOT NULL
                      )
                      AND NOT EXISTS (
                          SELECT 1
                          FROM [members].[Suspensions] AS s
                          WHERE s.[MemberId] = v.[AuthorId] AND s.[EndedAtUtc] IS NULL
                      )
                    ORDER BY v.[CreatedAtUtc] DESC, v.[AuthorId] ASC
                ) AS r
                ORDER BY r.[Priority] ASC, r.[CreatedAtUtc] DESC, r.[AuthorId] ASC
                """).ToListAsync(cancellationToken)
            : db.Database.SqlQuery<VouchRow>($"""
                SELECT TOP ({Vouches.MaxShown})
                    v.[AuthorId],
                    m.[DisplayName] AS [AuthorName],
                    v.[CreatedAtUtc],
                    v.[IsChampion],
                    v.[WithdrawnAtUtc],
                    (
                        SELECT COUNT(*)
                        FROM [members].[Vouches] AS vc
                        WHERE vc.[SubjectId] = {memberId}
                          AND vc.[WithdrawnAtUtc] IS NULL
                          AND NOT EXISTS (
                              SELECT 1
                              FROM [members].[Blocks] AS b
                              WHERE b.[BlockerId] = {memberId} AND b.[BlockedId] = vc.[AuthorId]
                          )
                          AND NOT EXISTS (
                              SELECT 1
                              FROM [members].[Departures] AS d
                              WHERE d.[MemberId] = vc.[AuthorId] AND d.[ConfirmedAtUtc] IS NOT NULL
                          )
                          AND NOT EXISTS (
                              SELECT 1
                              FROM [members].[Suspensions] AS s
                              WHERE s.[MemberId] = vc.[AuthorId] AND s.[EndedAtUtc] IS NULL
                          )
                    ) AS [TotalCount]
                FROM [members].[Vouches] AS v
                INNER JOIN [members].[Members] AS m ON v.[AuthorId] = m.[Id]
                WHERE v.[SubjectId] = {memberId}
                  AND (v.[WithdrawnAtUtc] IS NULL OR v.[IsChampion] = 1)
                  AND NOT EXISTS (
                      SELECT 1
                      FROM [members].[Blocks] AS b
                      WHERE b.[BlockerId] = {memberId} AND b.[BlockedId] = v.[AuthorId]
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM [members].[Departures] AS d
                      WHERE d.[MemberId] = v.[AuthorId] AND d.[ConfirmedAtUtc] IS NOT NULL
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM [members].[Suspensions] AS s
                      WHERE s.[MemberId] = v.[AuthorId] AND s.[EndedAtUtc] IS NULL
                  )
                ORDER BY v.[CreatedAtUtc] DESC, v.[AuthorId] ASC
                """).ToListAsync(cancellationToken);

    private static VouchState DetermineVouchState(
        Guid targetId, MemberRow? viewer, bool viewerIsChampion, bool isBlockedByYou, List<VouchResponse> shown)
    {
        if (isBlockedByYou || viewer is null or { IsSuspended: true } || viewer.Id == targetId)
            return VouchState.None;
        if (shown.Count > 0 && shown[0].AuthorId == viewer.Id)
            return shown[0].IsWithdrawn ? VouchState.None : VouchState.Given;
        return viewer.MayVouch || viewerIsChampion ? VouchState.Possible : VouchState.NeedsVerification;
    }

    private static int? DistanceKm(MemberRow? viewer, MemberRow target) =>
        viewer is null || viewer.Id == target.Id || viewer.Area is null || target.Area is null
            ? null
            : viewer.Area.DistanceKmTo(target.Area);

    private sealed record MemberRow(
        Guid Id,
        string AccountId,
        string DisplayName,
        DateTimeOffset JoinedAtUtc,
        Area? Area,
        bool IsSuspended,
        bool IsVerificationPending,
        bool IsBlockedByViewer,
        bool MayVouch,
        bool IsCommunityChampion);

    private sealed record VouchRow(
        Guid AuthorId, string AuthorName, DateTimeOffset CreatedAtUtc,
        bool IsChampion, DateTimeOffset? WithdrawnAtUtc, int TotalCount);
}
