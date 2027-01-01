using System.Text;
using System.Text.Json;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Places;
using CoopMarket.Modules;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record SalesReportStageCountDto(OpportunityStage Stage, int Count);
internal sealed record SalesReportProductCountDto(string ProductName, int MentionCount);
internal sealed record SalesReportLostReasonDto(string Reason, int Count);
internal sealed record SalesReportAttentionItemDto(
    Guid SalespersonMemberId, string SalespersonName, int MissingLogCount, DateTimeOffset OldestUnloggedAtUtc);
internal sealed record SalesReportTerritoryCoverageDto(
    string County, int MeetingCount, int OpportunityCount, bool HasZeroActivity);
internal sealed record SalesReportPersonRowDto(
    Guid SalespersonMemberId,
    string SalespersonName,
    bool IsActiveAffiliation,
    int MeetingsRequested,
    int MeetingsHeld,
    int NoShows,
    int ActiveOpportunities,
    int OrdersPlaced,
    decimal OrderValue,
    int MissingLogCount);

internal sealed record SalesTeamReportDto(
    DateOnly FromDate,
    DateOnly ToDate,
    int MeetingsRequested,
    int MeetingsConfirmed,
    int MeetingsHeld,
    int NoShows,
    int CancelledOrDeclined,
    int TotalOrders,
    decimal TotalOrderValue,
    decimal ConversionRatePercent,
    SalesReportStageCountDto[] PipelineByStage,
    SalesReportProductCountDto[] TopProducts,
    SalesReportLostReasonDto[] ClosedLostReasons,
    SalesReportAttentionItemDto[] AttentionRequired,
    SalesReportTerritoryCoverageDto[] TerritoryCoverage,
    SalesReportPersonRowDto[] Salespeople);

internal sealed record SalesCoachingNoteDto(Guid Id, string Note, DateTimeOffset CreatedAtUtc);

internal sealed record SalespersonDrillDownMeetingLogDto(
    Guid MeetingId,
    string RetailerName,
    DateTimeOffset ProposedStartUtc,
    MeetingAttendanceOutcome AttendanceOutcome,
    MeetingOverallResult OverallResult,
    string? Notes,
    bool OrderPlaced);

internal sealed record SalespersonDrillDownOpportunityDto(
    Guid Id, string RetailerName, OpportunityStage Stage, string? ClosedLostReason, DateTimeOffset LastActivityAtUtc);

internal sealed record SalespersonDrillDownTaskDto(
    Guid Id, string Title, DateTimeOffset DueAtUtc, bool IsOverdue, string? Notes);

internal sealed record SalespersonDrillDownDto(
    DateOnly FromDate,
    DateOnly ToDate,
    SalesReportPersonRowDto Summary,
    SalespersonDrillDownMeetingLogDto[] MeetingLogs,
    SalespersonDrillDownOpportunityDto[] Opportunities,
    SalespersonDrillDownTaskDto[] OverdueFollowUpTasks,
    SalesCoachingNoteDto[] CoachingNotes);

internal sealed record AddCoachingNoteInput(string? Note);

internal sealed record OutOfTerritoryVisitDto(
    Guid VisitId,
    Guid SalespersonMemberId,
    string SalespersonName,
    string[] AssignedPrimaryTerritories,
    Guid LocationId,
    string LocationName,
    string LocationCounty,
    DateTimeOffset VisitedAtUtc,
    VisitOutcome Outcome,
    bool OrderResulted,
    Guid? LinkedOrderId);

internal sealed record OutOfTerritoryOrderDto(
    Guid OrderId,
    string Indicator,
    Guid SalespersonMemberId,
    string SalespersonName,
    string[] AssignedPrimaryTerritories,
    Guid LocationId,
    string LocationName,
    string LocationCounty,
    DateTimeOffset OrderPlacedAtUtc,
    decimal OrderTotal);

internal sealed record OutOfTerritoryReportDto(
    DateOnly FromDate,
    DateOnly ToDate,
    bool HasActivity,
    OutOfTerritoryVisitDto[] Visits,
    OutOfTerritoryOrderDto[] Orders);

/// <summary>Wholesaler-scoped sales team activity reporting, drill-down, coaching notes, and CSV export.</summary>
internal sealed class SalesReports(
    CommerceDbContext db,
    IMemberDirectory members,
    IOrderingDirectory ordering,
    TimeProvider clock)
{
    public const int MaxRangeDays = 366;

    public (DateOnly From, DateOnly To, Dictionary<string, string[]>? Errors) ResolveDateRange(
        DateOnly? from, DateOnly? to)
    {
        DateOnly today = Ireland.Today(clock);
        DateOnly resolvedTo = to ?? today;
        DateOnly resolvedFrom = from ?? resolvedTo.AddDays(-29);
        if (resolvedFrom > resolvedTo)
        {
            return (resolvedFrom, resolvedTo, new Dictionary<string, string[]>
            {
                ["from"] = ["Start date must be on or before end date."]
            });
        }
        if (resolvedTo.DayNumber - resolvedFrom.DayNumber > MaxRangeDays)
        {
            return (resolvedFrom, resolvedTo, new Dictionary<string, string[]>
            {
                ["to"] = [$"Choose a date range of at most {MaxRangeDays} days."]
            });
        }
        return (resolvedFrom, resolvedTo, null);
    }

    public async Task<IResult> GetTeamReportAsync(
        Guid wholesalerMemberId, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var (fromDate, toDate, rangeErrors) = ResolveDateRange(from, to);
        if (rangeErrors is not null)
            return Results.ValidationProblem(rangeErrors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTeamReportDto report = await BuildTeamReportAsync(business.Id, fromDate, toDate, token);
        return Results.Ok(report);
    }

    public async Task<IResult> GetSalespersonReportAsync(
        Guid wholesalerMemberId, Guid salespersonId, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var (fromDate, toDate, rangeErrors) = ResolveDateRange(from, to);
        if (rangeErrors is not null)
            return Results.ValidationProblem(rangeErrors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        Affiliation? affiliation = await db.Affiliations.AsNoTracking()
            .Where(a => a.BusinessId == business.Id && a.SalespersonMemberId == salespersonId)
            .OrderByDescending(a => a.RequestedAtUtc)
            .FirstOrDefaultAsync(token);
        if (affiliation is null)
            return Results.NotFound();

        DateTimeOffset fromUtc = new(fromDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        DateTimeOffset toUtc = new(toDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc));
        DateTimeOffset now = clock.GetUtcNow();

        SalesTeamReportDto team = await BuildTeamReportAsync(business.Id, fromDate, toDate, token);
        SalesReportPersonRowDto summary = team.Salespeople.FirstOrDefault(s => s.SalespersonMemberId == salespersonId)
            ?? new SalesReportPersonRowDto(salespersonId, "Salesperson", affiliation.Status == AffiliationStatus.Accepted, 0, 0, 0, 0, 0, 0m, 0);

        MeetingRequest[] meetings = await db.MeetingRequests.AsNoTracking()
            .Where(m => m.WholesalerBusinessId == business.Id
                        && m.SalespersonMemberId == salespersonId
                        && m.ProposedStartUtc >= fromUtc
                        && m.ProposedStartUtc <= toUtc)
            .OrderByDescending(m => m.ProposedStartUtc)
            .ToArrayAsync(token);

        Guid[] meetingIds = [.. meetings.Select(m => m.Id)];
        PostMeetingLog[] logs = meetingIds.Length == 0
            ? []
            : await db.PostMeetingLogs.AsNoTracking()
                .Where(l => l.WholesalerBusinessId == business.Id && meetingIds.Contains(l.MeetingRequestId))
                .OrderByDescending(l => l.CreatedAtUtc)
                .ToArrayAsync(token);

        SalesOpportunity[] opps = await db.SalesOpportunities.AsNoTracking()
            .Where(o => o.WholesalerBusinessId == business.Id && o.SalespersonMemberId == salespersonId)
            .OrderByDescending(o => o.LastActivityAtUtc)
            .ToArrayAsync(token);

        Guid[] retailerIds = [.. meetings.Select(m => m.RetailerBusinessId).Concat(opps.Select(o => o.RetailerBusinessId)).Distinct()];
        Dictionary<Guid, string> retailerNames = retailerIds.Length == 0
            ? []
            : await db.Businesses.AsNoTracking()
                .Where(b => retailerIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Name, token);

        Dictionary<Guid, MeetingRequest> meetingMap = meetings.ToDictionary(m => m.Id);

        SalespersonCalendarEntry[] overdueTasks = await db.SalespersonCalendarEntries.AsNoTracking()
            .Where(e => e.SalespersonMemberId == salespersonId
                        && e.WholesalerBusinessId == business.Id
                        && e.Kind == CalendarEntryKind.FollowUpTask
                        && !e.IsCompleted
                        && e.StartUtc < now)
            .OrderBy(e => e.StartUtc)
            .ToArrayAsync(token);

        SalesCoachingNoteDto[] notes = await db.SalesCoachingNotes.AsNoTracking()
            .Where(n => n.WholesalerBusinessId == business.Id && n.SalespersonMemberId == salespersonId)
            .OrderByDescending(n => n.CreatedAtUtc)
            .Select(n => new SalesCoachingNoteDto(n.Id, n.Note, n.CreatedAtUtc))
            .ToArrayAsync(token);

        return Results.Ok(new SalespersonDrillDownDto(
            fromDate,
            toDate,
            summary,
            [
                .. logs.Select(l =>
                {
                    meetingMap.TryGetValue(l.MeetingRequestId, out MeetingRequest? m);
                    return new SalespersonDrillDownMeetingLogDto(
                        l.MeetingRequestId,
                        m is null ? "Retailer" : retailerNames.GetValueOrDefault(m.RetailerBusinessId) ?? "Retailer",
                        m?.ProposedStartUtc ?? l.CreatedAtUtc,
                        l.AttendanceOutcome,
                        l.OverallResult,
                        l.Notes,
                        l.OrderPlaced);
                })
            ],
            [
                .. opps.Select(o => new SalespersonDrillDownOpportunityDto(
                    o.Id,
                    retailerNames.GetValueOrDefault(o.RetailerBusinessId) ?? "Retailer",
                    o.Stage,
                    o.ClosedLostReason,
                    o.LastActivityAtUtc))
            ],
            [
                .. overdueTasks.Select(t => new SalespersonDrillDownTaskDto(
                    t.Id, t.Title, t.StartUtc, true, t.Notes))
            ],
            notes));
    }

    public async Task<IResult> AddCoachingNoteAsync(
        Guid wholesalerMemberId, Guid salespersonId, AddCoachingNoteInput input, CancellationToken token)
    {
        string? text = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (text is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["note"] = ["Enter a coaching note."]
            });
        }
        if (text.Length > SalesCoachingNote.NoteMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["note"] = [$"Coaching note must be at most {SalesCoachingNote.NoteMaxLength:N0} characters."]
            });
        }

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        bool hasAffiliation = await db.Affiliations.AsNoTracking().AnyAsync(
            a => a.BusinessId == business.Id && a.SalespersonMemberId == salespersonId, token);
        if (!hasAffiliation)
            return Results.NotFound();

        DateTimeOffset now = clock.GetUtcNow();
        var note = new SalesCoachingNote
        {
            Id = Guid.NewGuid(),
            WholesalerBusinessId = business.Id,
            SalespersonMemberId = salespersonId,
            AuthorMemberId = wholesalerMemberId,
            Note = text,
            CreatedAtUtc = now
        };
        db.SalesCoachingNotes.Add(note);
        await db.SaveChangesAsync(token);
        return Results.Created(
            $"/api/v1/commerce/reports/sales-team/{salespersonId}",
            new SalesCoachingNoteDto(note.Id, note.Note, note.CreatedAtUtc));
    }

    public async Task<IResult> ExportCsvAsync(
        Guid wholesalerMemberId, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var (fromDate, toDate, rangeErrors) = ResolveDateRange(from, to);
        if (rangeErrors is not null)
            return Results.ValidationProblem(rangeErrors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        SalesTeamReportDto report = await BuildTeamReportAsync(business.Id, fromDate, toDate, token);
        string csv = FormatCsv(report);
        byte[] bytes = Encoding.UTF8.GetBytes(csv);
        string fileName = $"sales-team-activity-{fromDate:yyyy-MM-dd}-to-{toDate:yyyy-MM-dd}.csv";
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    internal static decimal ComputeConversionRate(int heldMeetings, int ordersPlaced) =>
        heldMeetings <= 0 ? 0m : Math.Round((decimal)ordersPlaced / heldMeetings * 100m, 1);

    internal static string FormatCsv(SalesTeamReportDto report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Salesperson,ActiveAffiliation,MeetingsRequested,MeetingsHeld,NoShows,ActiveOpportunities,OrdersPlaced,OrderValueEUR,MissingLogs");
        foreach (SalesReportPersonRowDto row in report.Salespeople)
        {
            sb.Append(CsvCell(row.SalespersonName)).Append(',')
              .Append(row.IsActiveAffiliation ? "Yes" : "No").Append(',')
              .Append(row.MeetingsRequested).Append(',')
              .Append(row.MeetingsHeld).Append(',')
              .Append(row.NoShows).Append(',')
              .Append(row.ActiveOpportunities).Append(',')
              .Append(row.OrdersPlaced).Append(',')
              .Append(row.OrderValue.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(row.MissingLogCount)
              .AppendLine();
        }
        return sb.ToString();
    }

    internal static string CsvCell(string value)
    {
        string safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            ? $"'{value}"
            : value;
        bool needsQuote = safe.Contains(',') || safe.Contains('"') || safe.Contains('\n') || safe.Contains('\r');
        return needsQuote ? $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : safe;
    }

    private async Task<SalesTeamReportDto> BuildTeamReportAsync(
        Guid wholesalerBusinessId, DateOnly fromDate, DateOnly toDate, CancellationToken token)
    {
        DateTimeOffset fromUtc = new(fromDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        DateTimeOffset toUtc = new(toDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc));
        DateTimeOffset now = clock.GetUtcNow();

        Affiliation[] affiliations = await db.Affiliations.AsNoTracking()
            .Where(a => a.BusinessId == wholesalerBusinessId
                        && (a.Status == AffiliationStatus.Accepted || a.Status == AffiliationStatus.Ended))
            .OrderByDescending(a => a.Status == AffiliationStatus.Accepted)
            .ThenByDescending(a => a.RequestedAtUtc)
            .ToArrayAsync(token);

        var latestBySalesperson = affiliations
            .GroupBy(a => a.SalespersonMemberId)
            .ToDictionary(g => g.Key, g => g.First().Status == AffiliationStatus.Accepted);

        // Strictly scoped to this Wholesaler only (Decision Q7).
        MeetingRequest[] meetings = await db.MeetingRequests.AsNoTracking()
            .Include(m => m.ProductReferences)
            .Where(m => m.WholesalerBusinessId == wholesalerBusinessId
                        && m.ProposedStartUtc >= fromUtc
                        && m.ProposedStartUtc <= toUtc)
            .AsSplitQuery()
            .ToArrayAsync(token);

        PostMeetingLog[] logs = await db.PostMeetingLogs.AsNoTracking()
            .Where(l => l.WholesalerBusinessId == wholesalerBusinessId
                        && l.CreatedAtUtc >= fromUtc
                        && l.CreatedAtUtc <= toUtc)
            .ToArrayAsync(token);

        // Unlogged elapsed meetings (independent of date window so Wholesaler never misses stale ones).
        var unloggedElapsed = await db.MeetingRequests.AsNoTracking()
            .Where(m => m.WholesalerBusinessId == wholesalerBusinessId
                        && (m.Status == MeetingStatus.AwaitingLog
                            || (m.Status == MeetingStatus.Confirmed && m.ProposedStartUtc <= now)))
            .Select(m => new
            {
                m.Id,
                m.SalespersonMemberId,
                m.ProposedStartUtc,
                m.DurationMinutes,
                m.Status
            })
            .ToArrayAsync(token);

        Guid[] unloggedIds = [.. unloggedElapsed.Select(m => m.Id)];
        HashSet<Guid> loggedIds = unloggedIds.Length == 0
            ? []
            : [.. await db.PostMeetingLogs.AsNoTracking()
                .Where(l => unloggedIds.Contains(l.MeetingRequestId))
                .Select(l => l.MeetingRequestId)
                .ToArrayAsync(token)];

        var missingLogs = unloggedElapsed.Where(m =>
            !loggedIds.Contains(m.Id)
            && (m.Status == MeetingStatus.AwaitingLog || m.ProposedStartUtc.AddMinutes(m.DurationMinutes) <= now))
            .ToArray();

        SalesOpportunity[] opportunities = await db.SalesOpportunities.AsNoTracking()
            .Where(o => o.WholesalerBusinessId == wholesalerBusinessId)
            .ToArrayAsync(token);

        ProductOutreachMessage[] outreach = await db.ProductOutreachMessages.AsNoTracking()
            .Where(m => m.WholesalerBusinessId == wholesalerBusinessId
                        && m.SentAtUtc >= fromUtc
                        && m.SentAtUtc <= toUtc)
            .ToArrayAsync(token);

        WholesalerOrderMetric[] orders = await ordering.FindWholesalerSalesOrdersAsync(
            wholesalerBusinessId, fromUtc, toUtc, token);

        Guid[] salespersonIds =
        [
            .. latestBySalesperson.Keys
                .Concat(meetings.Select(m => m.SalespersonMemberId))
                .Concat(opportunities.Select(o => o.SalespersonMemberId))
                .Distinct()
        ];
        Dictionary<Guid, string> memberNames = salespersonIds.Length == 0
            ? []
            : await members.FindNamesAsync(salespersonIds, token);

        Guid[] retailerIds =
        [
            .. meetings.Select(m => m.RetailerBusinessId)
                .Concat(opportunities.Select(o => o.RetailerBusinessId))
                .Distinct()
        ];
        var retailers = retailerIds.Length == 0
            ? new Dictionary<Guid, (string Place, Guid OwnerMemberId)>()
            : (await db.Businesses.AsNoTracking()
                .Where(b => retailerIds.Contains(b.Id))
                .Select(b => new { b.Id, b.Place, b.OwnerMemberId })
                .ToArrayAsync(token))
                .ToDictionary(b => b.Id, b => (b.Place, b.OwnerMemberId));

        // Product mention aggregation (top 5).
        var productCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (MeetingRequest m in meetings)
        {
            foreach (MeetingProductReference pref in m.ProductReferences)
                productCounts[pref.ProductName] = productCounts.GetValueOrDefault(pref.ProductName) + 1;
        }
        foreach (ProductOutreachMessage msg in outreach)
            productCounts[msg.ProductName] = productCounts.GetValueOrDefault(msg.ProductName) + 1;
        foreach (PostMeetingLog log in logs)
        {
            if (string.IsNullOrWhiteSpace(log.ProductsDiscussedJson))
                continue;
            foreach (DiscussedProductInput p in DeserializeDiscussed(log.ProductsDiscussedJson))
            {
                if (!string.IsNullOrWhiteSpace(p.Name))
                    productCounts[p.Name] = productCounts.GetValueOrDefault(p.Name) + 1;
            }
        }
        SalesReportProductCountDto[] topProducts =
        [
            .. productCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .Select(kv => new SalesReportProductCountDto(kv.Key, kv.Value))
        ];

        // Closed Lost reason breakdown for opportunities updated in window.
        SalesReportLostReasonDto[] closedLostReasons =
        [
            .. opportunities
                .Where(o => o.Stage == OpportunityStage.ClosedLost && o.UpdatedAtUtc >= fromUtc && o.UpdatedAtUtc <= toUtc)
                .GroupBy(o => string.IsNullOrWhiteSpace(o.ClosedLostReason) ? "Unspecified" : o.ClosedLostReason.Trim(),
                    StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new SalesReportLostReasonDto(g.Key, g.Count()))
        ];

        // Territory coverage across all Irish counties.
        var meetingsByCounty = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (MeetingRequest m in meetings)
        {
            if (retailers.TryGetValue(m.RetailerBusinessId, out var r) && ExtractCounty(r.Place) is { } county)
                meetingsByCounty[county] = meetingsByCounty.GetValueOrDefault(county) + 1;
        }
        var oppsByCounty = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (SalesOpportunity o in opportunities)
        {
            if (retailers.TryGetValue(o.RetailerBusinessId, out var r) && ExtractCounty(r.Place) is { } county)
                oppsByCounty[county] = oppsByCounty.GetValueOrDefault(county) + 1;
        }
        SalesReportTerritoryCoverageDto[] territoryCoverage =
        [
            .. DeliveryRegions.Counties
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .Select(county =>
                {
                    int mc = meetingsByCounty.GetValueOrDefault(county);
                    int oc = oppsByCounty.GetValueOrDefault(county);
                    return new SalesReportTerritoryCoverageDto(county, mc, oc, mc == 0 && oc == 0);
                })
        ];

        // Attention required: salespeople with unlogged elapsed meetings.
        SalesReportAttentionItemDto[] attentionRequired =
        [
            .. missingLogs
                .GroupBy(m => m.SalespersonMemberId)
                .Select(g => new SalesReportAttentionItemDto(
                    g.Key,
                    memberNames.GetValueOrDefault(g.Key) ?? "Former member",
                    g.Count(),
                    g.Min(m => m.ProposedStartUtc)))
                .OrderByDescending(a => a.MissingLogCount)
                .ThenBy(a => a.OldestUnloggedAtUtc)
        ];

        // Per-salesperson metrics.
        Dictionary<Guid, WholesalerOrderMetric[]> ordersByBuyer = orders
            .GroupBy(o => o.BuyerMemberId)
            .ToDictionary(g => g.Key, g => g.ToArray());

        SalesReportPersonRowDto[] people =
        [
            .. salespersonIds.Select(spId =>
            {
                MeetingRequest[] spMeetings = [.. meetings.Where(m => m.SalespersonMemberId == spId)];
                PostMeetingLog[] spLogs = [.. logs.Where(l => l.SalespersonMemberId == spId)];
                SalesOpportunity[] spOpps = [.. opportunities.Where(o => o.SalespersonMemberId == spId)];
                Guid[] engagedBuyerIds =
                [
                    .. spMeetings.Select(m => m.RetailerMemberId)
                        .Concat(spOpps.Select(o => retailers.GetValueOrDefault(o.RetailerBusinessId).OwnerMemberId))
                        .Where(id => id != Guid.Empty)
                        .Distinct()
                ];
                WholesalerOrderMetric[] spOrders =
                [
                    .. engagedBuyerIds.SelectMany(bid => ordersByBuyer.GetValueOrDefault(bid) ?? [])
                ];
                return new SalesReportPersonRowDto(
                    spId,
                    memberNames.GetValueOrDefault(spId) ?? "Former member",
                    latestBySalesperson.GetValueOrDefault(spId),
                    spMeetings.Length,
                    spLogs.Count(l => l.AttendanceOutcome == MeetingAttendanceOutcome.Completed),
                    spLogs.Count(l => l.AttendanceOutcome == MeetingAttendanceOutcome.NoShow),
                    spOpps.Count(o => o.Stage is not (OpportunityStage.OrderPlaced or OpportunityStage.ClosedLost)),
                    spOrders.Length,
                    spOrders.Sum(o => o.Total),
                    missingLogs.Count(m => m.SalespersonMemberId == spId));
            })
            .OrderByDescending(p => p.IsActiveAffiliation)
            .ThenByDescending(p => p.MeetingsHeld)
            .ThenBy(p => p.SalespersonName, StringComparer.OrdinalIgnoreCase)
        ];

        int totalHeld = logs.Count(l => l.AttendanceOutcome == MeetingAttendanceOutcome.Completed);
        int totalOrders = orders.Length;
        decimal totalOrderValue = orders.Sum(o => o.Total);

        SalesReportStageCountDto[] pipelineByStage =
        [
            .. Enum.GetValues<OpportunityStage>()
                .OrderBy(s => (int)s)
                .Select(stage => new SalesReportStageCountDto(stage, opportunities.Count(o => o.Stage == stage)))
        ];

        return new SalesTeamReportDto(
            fromDate,
            toDate,
            meetings.Length,
            meetings.Count(m => m.Status is MeetingStatus.Confirmed or MeetingStatus.AwaitingLog or MeetingStatus.Completed),
            totalHeld,
            logs.Count(l => l.AttendanceOutcome == MeetingAttendanceOutcome.NoShow),
            meetings.Count(m => m.Status is MeetingStatus.Cancelled or MeetingStatus.Declined),
            totalOrders,
            totalOrderValue,
            ComputeConversionRate(totalHeld, totalOrders),
            pipelineByStage,
            topProducts,
            closedLostReasons,
            attentionRequired,
            territoryCoverage,
            people);
    }

    private static string? ExtractCounty(string place)
    {
        int at = place.LastIndexOf(", ", StringComparison.Ordinal);
        if (at < 0)
            return null;
        string candidate = place[(at + 2)..].Replace("Co. ", "", StringComparison.Ordinal).Trim();
        return DeliveryRegions.Counties.FirstOrDefault(c => string.Equals(c, candidate, StringComparison.OrdinalIgnoreCase));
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

    public async Task<IResult> GetOutOfTerritoryReportAsync(
        Guid wholesalerMemberId, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var (fromDate, toDate, rangeErrors) = ResolveDateRange(from, to);
        if (rangeErrors is not null)
            return Results.ValidationProblem(rangeErrors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        return Results.Ok(await BuildOutOfTerritoryReportAsync(business.Id, fromDate, toDate, token));
    }

    public async Task<IResult> ExportOutOfTerritoryCsvAsync(
        Guid wholesalerMemberId, DateOnly? from, DateOnly? to, CancellationToken token)
    {
        var (fromDate, toDate, rangeErrors) = ResolveDateRange(from, to);
        if (rangeErrors is not null)
            return Results.ValidationProblem(rangeErrors);

        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(b => b.OwnerMemberId == wholesalerMemberId, token);
        if (business is null)
            return Results.Forbid();

        OutOfTerritoryReportDto report = await BuildOutOfTerritoryReportAsync(business.Id, fromDate, toDate, token);
        var sb = new StringBuilder();
        sb.AppendLine("RecordType,Indicator,Date,Salesperson,AssignedTerritories,LocationName,LocationCounty,OutcomeOrStatus,OrderTotalEUR");
        foreach (OutOfTerritoryVisitDto v in report.Visits)
        {
            sb.Append("Visit,OOT,")
              .Append(v.VisitedAtUtc.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(CsvCell(v.SalespersonName)).Append(',')
              .Append(CsvCell(string.Join("; ", v.AssignedPrimaryTerritories))).Append(',')
              .Append(CsvCell(v.LocationName)).Append(',')
              .Append(CsvCell(v.LocationCounty)).Append(',')
              .Append(v.Outcome).Append(',')
              .AppendLine();
        }
        foreach (OutOfTerritoryOrderDto o in report.Orders)
        {
            sb.Append("Order,OOT,")
              .Append(o.OrderPlacedAtUtc.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(CsvCell(o.SalespersonName)).Append(',')
              .Append(CsvCell(string.Join("; ", o.AssignedPrimaryTerritories))).Append(',')
              .Append(CsvCell(o.LocationName)).Append(',')
              .Append(CsvCell(o.LocationCounty)).Append(',')
              .Append("OrderPlaced,")
              .Append(o.OrderTotal.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
              .AppendLine();
        }

        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return Results.File(
            bytes,
            "text/csv; charset=utf-8",
            $"out-of-territory-{fromDate:yyyy-MM-dd}-to-{toDate:yyyy-MM-dd}.csv");
    }

    private async Task<OutOfTerritoryReportDto> BuildOutOfTerritoryReportAsync(
        Guid wholesalerBusinessId, DateOnly fromDate, DateOnly toDate, CancellationToken token)
    {
        DateTimeOffset fromUtc = new(fromDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        DateTimeOffset toUtc = new(toDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc));

        LocationVisit[] ootVisits = await db.LocationVisits.AsNoTracking()
            .Where(v => v.WholesalerBusinessId == wholesalerBusinessId
                        && v.IsOutOfTerritory
                        && v.VisitedAtUtc >= fromUtc
                        && v.VisitedAtUtc <= toUtc)
            .OrderByDescending(v => v.VisitedAtUtc)
            .ToArrayAsync(token);

        TradeLocation[] locations = await db.TradeLocations.AsNoTracking()
            .Where(l => l.WholesalerBusinessId == wholesalerBusinessId)
            .ToArrayAsync(token);
        Dictionary<Guid, TradeLocation> locationsById = locations.ToDictionary(l => l.Id);

        WholesalerOrderMetric[] orders = await ordering.FindWholesalerSalesOrdersAsync(
            wholesalerBusinessId, fromUtc, toUtc, token);

        var assignedTerritories = await (
            from assignment in db.SalesTerritoryAssignments.AsNoTracking()
            join territory in db.SalesTerritories.AsNoTracking() on assignment.TerritoryId equals territory.Id
            where assignment.WholesalerBusinessId == wholesalerBusinessId && territory.IsActive
            select new { assignment.SalespersonMemberId, territory.Id, territory.Name })
            .ToArrayAsync(token);

        Guid[] activeTerritoryIds = [.. assignedTerritories.Select(t => t.Id).Distinct()];
        Dictionary<Guid, string[]> countiesByTerritory = activeTerritoryIds.Length == 0
            ? []
            : (await db.SalesTerritoryCounties.AsNoTracking()
                .Where(c => activeTerritoryIds.Contains(c.TerritoryId))
                .ToArrayAsync(token))
                .GroupBy(c => c.TerritoryId)
                .ToDictionary(g => g.Key, g => g.Select(c => c.County).ToArray());

        Dictionary<Guid, string[]> territoryNamesByRep = assignedTerritories
            .GroupBy(t => t.SalespersonMemberId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToArray());

        Dictionary<Guid, HashSet<string>> territoryCountiesByRep = assignedTerritories
            .GroupBy(t => t.SalespersonMemberId)
            .ToDictionary(
                g => g.Key,
                g => new HashSet<string>(
                    g.SelectMany(x => countiesByTerritory.GetValueOrDefault(x.Id) ?? []),
                    StringComparer.OrdinalIgnoreCase));

        Guid[] salespersonIds =
        [
            .. ootVisits.Select(v => v.SalespersonMemberId)
                .Concat(locations.Where(l => l.PrimarySalespersonMemberId != null).Select(l => l.PrimarySalespersonMemberId!.Value))
                .Distinct()
        ];
        Dictionary<Guid, string> memberNames = salespersonIds.Length == 0
            ? []
            : await members.FindNamesAsync(salespersonIds, token);

        OutOfTerritoryVisitDto[] visitDtos =
        [
            .. ootVisits.Select(v =>
            {
                locationsById.TryGetValue(v.LocationId, out TradeLocation? loc);
                return new OutOfTerritoryVisitDto(
                    v.Id,
                    v.SalespersonMemberId,
                    memberNames.GetValueOrDefault(v.SalespersonMemberId) ?? "Former member",
                    territoryNamesByRep.GetValueOrDefault(v.SalespersonMemberId) ?? [],
                    v.LocationId,
                    loc?.Name ?? "Location",
                    loc?.County ?? "",
                    v.VisitedAtUtc,
                    v.Outcome,
                    v.Outcome == VisitOutcome.OrderPlaced || v.LinkedOrderId != null,
                    v.LinkedOrderId);
            })
        ];

        var orderDtos = new List<OutOfTerritoryOrderDto>();
        var seenOrderIds = new HashSet<Guid>();
        Dictionary<Guid, WholesalerOrderMetric> ordersById = orders.ToDictionary(o => o.OrderId);
        foreach (LocationVisit v in ootVisits)
        {
            if (v.LinkedOrderId is { } oid && seenOrderIds.Add(oid) && ordersById.TryGetValue(oid, out WholesalerOrderMetric? om))
            {
                locationsById.TryGetValue(v.LocationId, out TradeLocation? loc);
                orderDtos.Add(new OutOfTerritoryOrderDto(
                    oid,
                    "OOT",
                    v.SalespersonMemberId,
                    memberNames.GetValueOrDefault(v.SalespersonMemberId) ?? "Former member",
                    territoryNamesByRep.GetValueOrDefault(v.SalespersonMemberId) ?? [],
                    v.LocationId,
                    loc?.Name ?? "Location",
                    loc?.County ?? "",
                    om.PlacedAtUtc,
                    om.Total));
            }
        }

        Dictionary<Guid, TradeLocation[]> locationsByBuyer = locations
            .Where(l => l.RetailerMemberId != null && l.PrimarySalespersonMemberId != null)
            .GroupBy(l => l.RetailerMemberId!.Value)
            .ToDictionary(g => g.Key, g => g.ToArray());

        foreach (WholesalerOrderMetric order in orders)
        {
            if (seenOrderIds.Contains(order.OrderId))
                continue;
            if (!locationsByBuyer.TryGetValue(order.BuyerMemberId, out TradeLocation[]? buyerLocs))
                continue;
            TradeLocation loc = buyerLocs[0];
            Guid repId = loc.PrimarySalespersonMemberId!.Value;
            bool isOot = !territoryCountiesByRep.TryGetValue(repId, out HashSet<string>? repCounties)
                         || !repCounties.Contains(loc.County);
            if (!isOot)
                continue;

            seenOrderIds.Add(order.OrderId);
            orderDtos.Add(new OutOfTerritoryOrderDto(
                order.OrderId,
                "OOT",
                repId,
                memberNames.GetValueOrDefault(repId) ?? "Former member",
                territoryNamesByRep.GetValueOrDefault(repId) ?? [],
                loc.Id,
                loc.Name,
                loc.County,
                order.PlacedAtUtc,
                order.Total));
        }

        OutOfTerritoryOrderDto[] sortedOrders = [.. orderDtos.OrderByDescending(o => o.OrderPlacedAtUtc)];
        return new OutOfTerritoryReportDto(
            fromDate,
            toDate,
            visitDtos.Length > 0 || sortedOrders.Length > 0,
            visitDtos,
            sortedOrders);
    }
}
