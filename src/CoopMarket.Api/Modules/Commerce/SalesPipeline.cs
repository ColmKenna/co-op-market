using System.Text.Json;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Ordering;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record CreateOpportunityInput(Guid WholesalerBusinessId, Guid RetailerBusinessId);

internal sealed record ChangeOpportunityStageInput(string? Stage, string? ClosedLostReason = null);

internal sealed record PipelineOpportunityDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    string RetailerPlace,
    OpportunityStage Stage,
    string? ClosedLostReason,
    DateTimeOffset LastActivityAtUtc,
    bool IsGoneCold,
    int DaysSinceActivity,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

internal sealed record PipelineBoardDto(
    PipelineOpportunityDto[] Items,
    MeetingWholesalerOption[] AffiliatedWholesalers,
    Guid? WholesalerFilter);

internal sealed record OpportunityTransitionDto(
    Guid Id,
    OpportunityStage? FromStage,
    OpportunityStage ToStage,
    string? Reason,
    bool IsAutomatic,
    DateTimeOffset ChangedAtUtc);

internal sealed record OpportunityMeetingDto(
    Guid Id,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    MeetingLocationType LocationType,
    MeetingStatus Status,
    string Agenda,
    MeetingAttendanceOutcome? AttendanceOutcome,
    MeetingOverallResult? OverallResult,
    string? LogNotes,
    bool OrderPlaced);

internal sealed record OpportunityTaskDto(
    Guid Id,
    string Title,
    DateTimeOffset StartUtc,
    int DurationMinutes,
    bool IsCompleted,
    string? Notes);

internal sealed record OpportunityDetailDto(
    PipelineOpportunityDto Opportunity,
    OpportunityTransitionDto[] Transitions,
    OpportunityMeetingDto[] Meetings,
    OpportunityTaskDto[] FollowUpTasks,
    string[] ProductsDiscussed,
    RetailerOrderHistoryItem[] LinkedOrders,
    decimal TotalOrderValue);

/// <summary>Manages each Salesperson's 7-stage opportunity pipeline across represented Wholesalers.</summary>
internal sealed class SalesPipeline(
    CommerceDbContext db,
    IOrderingDirectory ordering,
    TimeProvider clock)
{
    public static bool ComputeIsGoneCold(OpportunityStage stage, DateTimeOffset lastActivityAtUtc, DateTimeOffset now) =>
        stage is not (OpportunityStage.OrderPlaced or OpportunityStage.ClosedLost)
        && (now - lastActivityAtUtc) >= TimeSpan.FromDays(SalesOpportunity.GoneColdDays);

    public async Task<SalesOpportunity> RecordPlatformActivityAsync(
        Guid salespersonMemberId,
        Guid wholesalerBusinessId,
        Guid retailerBusinessId,
        OpportunityStage targetStage,
        string reason,
        DateTimeOffset now,
        CancellationToken token)
    {
        SalesOpportunity? opportunity = await db.SalesOpportunities.SingleOrDefaultAsync(
            o => o.SalespersonMemberId == salespersonMemberId
                 && o.WholesalerBusinessId == wholesalerBusinessId
                 && o.RetailerBusinessId == retailerBusinessId,
            token);

        if (opportunity is null)
        {
            opportunity = new SalesOpportunity
            {
                Id = Guid.NewGuid(),
                SalespersonMemberId = salespersonMemberId,
                WholesalerBusinessId = wholesalerBusinessId,
                RetailerBusinessId = retailerBusinessId,
                Stage = targetStage,
                LastActivityAtUtc = now,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.SalesOpportunities.Add(opportunity);
            db.SalesOpportunityTransitions.Add(new SalesOpportunityTransition
            {
                Id = Guid.NewGuid(),
                OpportunityId = opportunity.Id,
                FromStage = null,
                ToStage = targetStage,
                ChangedByMemberId = salespersonMemberId,
                Reason = Truncate(reason, SalesOpportunity.ReasonMaxLength),
                IsAutomatic = true,
                ChangedAtUtc = now
            });
            return opportunity;
        }

        // Never auto-reopen a manually ClosedLost opportunity on background/outreach activity.
        OpportunityStage previousStage = opportunity.Stage;
        bool shouldAdvance = previousStage != OpportunityStage.ClosedLost
                             && targetStage != OpportunityStage.ClosedLost
                             && targetStage > previousStage;
        if (shouldAdvance)
        {
            opportunity.Stage = targetStage;
            opportunity.ClosedLostReason = null;
            db.SalesOpportunityTransitions.Add(new SalesOpportunityTransition
            {
                Id = Guid.NewGuid(),
                OpportunityId = opportunity.Id,
                FromStage = previousStage,
                ToStage = targetStage,
                ChangedByMemberId = salespersonMemberId,
                Reason = Truncate(reason, SalesOpportunity.ReasonMaxLength),
                IsAutomatic = true,
                ChangedAtUtc = now
            });
        }

        opportunity.LastActivityAtUtc = now;
        opportunity.UpdatedAtUtc = now;
        return opportunity;
    }

    public async Task<PipelineBoardDto> GetBoardAsync(
        Guid salespersonMemberId, Guid? wholesalerFilter, CancellationToken token)
    {
        MeetingWholesalerOption[] affiliated = await (
            from affiliation in db.Affiliations.AsNoTracking()
            join business in db.Businesses.AsNoTracking() on affiliation.BusinessId equals business.Id
            where affiliation.SalespersonMemberId == salespersonMemberId
                  && affiliation.Status == AffiliationStatus.Accepted
                  && !business.IsHidden
            orderby business.Name, business.Id
            select new MeetingWholesalerOption(business.Id, business.Name, business.Place))
            .ToArrayAsync(token);

        IQueryable<SalesOpportunity> query = db.SalesOpportunities.AsNoTracking()
            .Where(o => o.SalespersonMemberId == salespersonMemberId);
        if (wholesalerFilter is { } filterId && filterId != Guid.Empty)
            query = query.Where(o => o.WholesalerBusinessId == filterId);

        SalesOpportunity[] rows = await query
            .OrderByDescending(o => o.LastActivityAtUtc)
            .ThenBy(o => o.Id)
            .Take(200)
            .ToArrayAsync(token);

        if (rows.Length == 0)
            return new PipelineBoardDto([], affiliated, wholesalerFilter);

        Guid[] businessIds = [.. rows.SelectMany(r => new[] { r.WholesalerBusinessId, r.RetailerBusinessId }).Distinct()];
        var businesses = await db.Businesses.AsNoTracking()
            .Where(b => businessIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => new { b.Name, b.Place }, token);

        DateTimeOffset now = clock.GetUtcNow();
        PipelineOpportunityDto[] items =
        [
            .. rows.Select(r => ToDto(
                r,
                businesses.GetValueOrDefault(r.WholesalerBusinessId)?.Name ?? "Wholesaler",
                businesses.GetValueOrDefault(r.RetailerBusinessId)?.Name ?? "Retailer",
                businesses.GetValueOrDefault(r.RetailerBusinessId)?.Place ?? "",
                now))
        ];
        return new PipelineBoardDto(items, affiliated, wholesalerFilter);
    }

    public async Task<IResult> CreateAsync(
        Guid salespersonMemberId, CreateOpportunityInput input, CancellationToken token)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.WholesalerBusinessId == Guid.Empty)
            errors["wholesalerBusinessId"] = ["Choose the wholesaler you represent."];
        if (input.RetailerBusinessId == Guid.Empty)
            errors["retailerBusinessId"] = ["Choose a retailer."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        bool affiliated = await db.Affiliations.AsNoTracking().AnyAsync(
            a => a.SalespersonMemberId == salespersonMemberId
                 && a.BusinessId == input.WholesalerBusinessId
                 && a.Status == AffiliationStatus.Accepted,
            token);
        if (!affiliated)
            return Results.Forbid();

        var wholesaler = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == input.WholesalerBusinessId && !b.IsHidden)
            .Select(b => new { b.Id, b.Name })
            .SingleOrDefaultAsync(token);
        if (wholesaler is null)
            return Results.Forbid();

        var retailer = await (
            from business in db.Businesses.AsNoTracking()
            join role in db.MemberRoles.AsNoTracking() on business.OwnerMemberId equals role.MemberId
            where business.Id == input.RetailerBusinessId
                  && role.Role == CommerceRole.Retailer
                  && business.IsComplete
                  && !business.IsHidden
            select new { business.Id, business.Name, business.Place, business.OwnerMemberId })
            .SingleOrDefaultAsync(token);
        if (retailer is null || retailer.OwnerMemberId == salespersonMemberId)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["retailerBusinessId"] = ["Choose an active retailer business."]
            });
        }

        bool exists = await db.SalesOpportunities.AsNoTracking().AnyAsync(
            o => o.SalespersonMemberId == salespersonMemberId
                 && o.WholesalerBusinessId == wholesaler.Id
                 && o.RetailerBusinessId == retailer.Id,
            token);
        if (exists)
            return Results.Conflict(new { message = "An opportunity already exists for this retailer and wholesaler." });

        DateTimeOffset now = clock.GetUtcNow();
        var opportunity = new SalesOpportunity
        {
            Id = Guid.NewGuid(),
            SalespersonMemberId = salespersonMemberId,
            WholesalerBusinessId = wholesaler.Id,
            RetailerBusinessId = retailer.Id,
            Stage = OpportunityStage.Prospecting,
            LastActivityAtUtc = now,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.SalesOpportunities.Add(opportunity);
        db.SalesOpportunityTransitions.Add(new SalesOpportunityTransition
        {
            Id = Guid.NewGuid(),
            OpportunityId = opportunity.Id,
            FromStage = null,
            ToStage = OpportunityStage.Prospecting,
            ChangedByMemberId = salespersonMemberId,
            Reason = "Added manually to pipeline",
            IsAutomatic = false,
            ChangedAtUtc = now
        });
        await db.SaveChangesAsync(token);

        PipelineOpportunityDto dto = ToDto(opportunity, wholesaler.Name, retailer.Name, retailer.Place, now);
        return Results.Created($"/api/v1/pipeline/{opportunity.Id}", dto);
    }

    public async Task<IResult> GetDetailAsync(Guid id, Guid salespersonMemberId, CancellationToken token)
    {
        SalesOpportunity? opportunity = await db.SalesOpportunities.AsNoTracking()
            .Include(o => o.Transitions)
            .SingleOrDefaultAsync(o => o.Id == id, token);
        if (opportunity is null)
            return Results.NotFound();
        if (opportunity.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        var businesses = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == opportunity.WholesalerBusinessId || b.Id == opportunity.RetailerBusinessId)
            .ToDictionaryAsync(b => b.Id, b => new { b.Name, b.Place, b.OwnerMemberId }, token);
        if (!businesses.TryGetValue(opportunity.WholesalerBusinessId, out var wholesaler) ||
            !businesses.TryGetValue(opportunity.RetailerBusinessId, out var retailer))
            return Results.NotFound();

        MeetingRequest[] meetings = await db.MeetingRequests.AsNoTracking()
            .Include(m => m.ProductReferences)
            .Where(m => m.SalespersonMemberId == salespersonMemberId
                        && m.WholesalerBusinessId == opportunity.WholesalerBusinessId
                        && m.RetailerBusinessId == opportunity.RetailerBusinessId)
            .OrderByDescending(m => m.ProposedStartUtc)
            .AsSplitQuery()
            .ToArrayAsync(token);

        Guid[] meetingIds = [.. meetings.Select(m => m.Id)];
        Dictionary<Guid, PostMeetingLog> logsByMeeting = meetingIds.Length == 0
            ? []
            : await db.PostMeetingLogs.AsNoTracking()
                .Where(l => meetingIds.Contains(l.MeetingRequestId))
                .ToDictionaryAsync(l => l.MeetingRequestId, token);

        SalespersonCalendarEntry[] tasks = meetingIds.Length == 0
            ? []
            : await db.SalespersonCalendarEntries.AsNoTracking()
                .Where(e => e.SalespersonMemberId == salespersonMemberId
                            && e.Kind == CalendarEntryKind.FollowUpTask
                            && e.RelatedMeetingId != null
                            && meetingIds.Contains(e.RelatedMeetingId.Value))
                .OrderBy(e => e.StartUtc)
                .ToArrayAsync(token);

        string[] outreachProducts = await db.ProductOutreachMessages.AsNoTracking()
            .Where(m => m.SalespersonMemberId == salespersonMemberId
                        && m.WholesalerBusinessId == opportunity.WholesalerBusinessId
                        && m.RetailerBusinessId == opportunity.RetailerBusinessId)
            .Select(m => m.ProductName)
            .ToArrayAsync(token);

        HashSet<string> productNames = new(StringComparer.OrdinalIgnoreCase);
        foreach (string p in outreachProducts)
            productNames.Add(p);
        foreach (MeetingRequest meeting in meetings)
        {
            foreach (MeetingProductReference pref in meeting.ProductReferences)
                productNames.Add(pref.ProductName);
            if (logsByMeeting.TryGetValue(meeting.Id, out PostMeetingLog? log) &&
                !string.IsNullOrWhiteSpace(log.ProductsDiscussedJson))
            {
                foreach (DiscussedProductInput discussed in DeserializeDiscussed(log.ProductsDiscussedJson))
                {
                    if (!string.IsNullOrWhiteSpace(discussed.Name))
                        productNames.Add(discussed.Name);
                }
            }
        }

        RetailerOrderHistoryItem[] orders = await ordering.FindRetailerPurchaseHistoryAsync(
            opportunity.WholesalerBusinessId, retailer.OwnerMemberId, token);
        decimal totalOrderValue = orders.Sum(o => o.Total);

        DateTimeOffset now = clock.GetUtcNow();
        var detail = new OpportunityDetailDto(
            ToDto(opportunity, wholesaler.Name, retailer.Name, retailer.Place, now),
            [
                .. opportunity.Transitions
                    .OrderByDescending(t => t.ChangedAtUtc)
                    .Select(t => new OpportunityTransitionDto(t.Id, t.FromStage, t.ToStage, t.Reason, t.IsAutomatic, t.ChangedAtUtc))
            ],
            [
                .. meetings.Select(m =>
                {
                    logsByMeeting.TryGetValue(m.Id, out PostMeetingLog? log);
                    return new OpportunityMeetingDto(
                        m.Id, m.ProposedStartUtc, m.DurationMinutes, m.LocationType, m.Status, m.Agenda,
                        log?.AttendanceOutcome, log?.OverallResult, log?.Notes, log?.OrderPlaced ?? false);
                })
            ],
            [
                .. tasks.Select(t => new OpportunityTaskDto(
                    t.Id, t.Title, t.StartUtc, t.DurationMinutes, t.IsCompleted, t.Notes))
            ],
            [.. productNames.Order(StringComparer.OrdinalIgnoreCase)],
            orders,
            totalOrderValue);

        return Results.Ok(detail);
    }

    public async Task<IResult> ChangeStageAsync(
        Guid id, Guid salespersonMemberId, ChangeOpportunityStageInput input, CancellationToken token)
    {
        if (!Enum.TryParse(input.Stage, ignoreCase: true, out OpportunityStage targetStage) ||
            !Enum.IsDefined(targetStage))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["stage"] = ["Choose a valid pipeline stage."]
            });
        }

        string? reason = string.IsNullOrWhiteSpace(input.ClosedLostReason) ? null : input.ClosedLostReason.Trim();
        if (targetStage == OpportunityStage.ClosedLost && reason is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["closedLostReason"] = ["A reason is required when marking an opportunity Closed Lost."]
            });
        }
        if (reason?.Length > SalesOpportunity.ReasonMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["closedLostReason"] = [$"Reason must be at most {SalesOpportunity.ReasonMaxLength} characters."]
            });
        }

        SalesOpportunity? opportunity = await db.SalesOpportunities.SingleOrDefaultAsync(o => o.Id == id, token);
        if (opportunity is null)
            return Results.NotFound();
        if (opportunity.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        DateTimeOffset now = clock.GetUtcNow();
        OpportunityStage previousStage = opportunity.Stage;
        opportunity.Stage = targetStage;
        opportunity.ClosedLostReason = targetStage == OpportunityStage.ClosedLost ? reason : null;
        opportunity.LastActivityAtUtc = now;
        opportunity.UpdatedAtUtc = now;
        db.SalesOpportunityTransitions.Add(new SalesOpportunityTransition
        {
            Id = Guid.NewGuid(),
            OpportunityId = opportunity.Id,
            FromStage = previousStage,
            ToStage = targetStage,
            ChangedByMemberId = salespersonMemberId,
            Reason = targetStage == OpportunityStage.ClosedLost ? reason : "Updated manually",
            IsAutomatic = false,
            ChangedAtUtc = now
        });
        await db.SaveChangesAsync(token);

        var names = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == opportunity.WholesalerBusinessId || b.Id == opportunity.RetailerBusinessId)
            .ToDictionaryAsync(b => b.Id, b => new { b.Name, b.Place }, token);
        return Results.Ok(ToDto(
            opportunity,
            names.GetValueOrDefault(opportunity.WholesalerBusinessId)?.Name ?? "Wholesaler",
            names.GetValueOrDefault(opportunity.RetailerBusinessId)?.Name ?? "Retailer",
            names.GetValueOrDefault(opportunity.RetailerBusinessId)?.Place ?? "",
            now));
    }

    private static PipelineOpportunityDto ToDto(
        SalesOpportunity opp, string wholesalerName, string retailerName, string retailerPlace, DateTimeOffset now)
    {
        bool isGoneCold = ComputeIsGoneCold(opp.Stage, opp.LastActivityAtUtc, now);
        int days = Math.Max(0, (int)Math.Floor((now - opp.LastActivityAtUtc).TotalDays));
        return new PipelineOpportunityDto(
            opp.Id,
            opp.WholesalerBusinessId,
            wholesalerName,
            opp.RetailerBusinessId,
            retailerName,
            retailerPlace,
            opp.Stage,
            opp.ClosedLostReason,
            opp.LastActivityAtUtc,
            isGoneCold,
            days,
            opp.CreatedAtUtc,
            opp.UpdatedAtUtc);
    }

    private static DiscussedProductInput[] DeserializeDiscussed(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<DiscussedProductInput[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
