using System.Text.Json;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed record MeetingRetailerItem(Guid BusinessId, string Name, string Place);

internal sealed record MeetingWholesalerOption(Guid BusinessId, string Name, string Place);

internal sealed record MeetingProductRefDto(
    Guid ProductId, string Name, Guid? ImageId, decimal? RetailerUnitPrice, bool IsAvailable);

internal sealed record MeetingSummaryDto(
    Guid Id,
    Guid SalespersonMemberId,
    string SalespersonName,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    string RetailerPlace,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    MeetingLocationType LocationType,
    string Agenda,
    MeetingStatus Status,
    int RescheduleRoundCount,
    bool ProposedByOther,
    string? CancelReason,
    string? DeclineReason,
    DateTimeOffset CreatedAtUtc,
    MeetingProductRefDto[] ProductReferences,
    string Region = "",
    int RetailerColorIndex = 0,
    bool HasScheduleConflict = false,
    MeetingConflictDto[]? ConflictingMeetings = null);

internal sealed record CalendarEntryDto(
    Guid Id,
    CalendarEntryKind Kind,
    string Title,
    string? Notes,
    DateTimeOffset StartUtc,
    int DurationMinutes,
    Guid? WholesalerBusinessId,
    string? WholesalerName,
    Guid? RelatedMeetingId,
    string? Region,
    bool IsCompleted);

internal sealed record TerritoryGroupDto(
    string Region,
    DateOnly WeekStart,
    int MeetingCount,
    Guid[] MeetingIds);

internal sealed record CalendarMeetingItemDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    string RetailerPlace,
    string Region,
    int RetailerColorIndex,
    DateTimeOffset ProposedStartUtc,
    int DurationMinutes,
    MeetingLocationType LocationType,
    string Agenda,
    MeetingStatus Status,
    bool ProposedByOther,
    bool HasScheduleConflict,
    bool IsTerritoryGroup,
    DateOnly Day);

internal sealed record SalespersonCalendarDto(
    string View,
    DateOnly AnchorDate,
    DateOnly StartDate,
    DateOnly EndDate,
    string? RegionFilter,
    string[] AvailableRegions,
    CalendarMeetingItemDto[] Meetings,
    CalendarEntryDto[] Entries,
    TerritoryGroupDto[] TerritoryGroups);

internal sealed record CreateBlockedTimeInput(
    string? Title,
    DateTimeOffset? StartUtc,
    int DurationMinutes,
    string? Notes = null);

internal sealed record DiscussedProductInput(Guid ProductId, string Name, string InterestLevel);

internal sealed record FollowUpTaskInput(string? Title, DateTimeOffset? DueAtUtc, int DurationMinutes = 30, string? Notes = null);

internal sealed record SavePostMeetingLogInput(
    string? AttendanceOutcome,
    string? OverallResult,
    string? Notes,
    bool OrderPlaced = false,
    DiscussedProductInput[]? ProductsDiscussed = null,
    FollowUpTaskInput[]? FollowUpTasks = null);

internal sealed record PostMeetingLogEditDto(
    Guid Id, DateTimeOffset EditedAtUtc, string ChangedFields,
    MeetingAttendanceOutcome PreviousAttendanceOutcome, MeetingOverallResult PreviousOverallResult,
    string? PreviousNotes, bool PreviousOrderPlaced);

internal sealed record PostMeetingLogDto(
    Guid Id, MeetingAttendanceOutcome AttendanceOutcome, MeetingOverallResult OverallResult,
    string? Notes, bool OrderPlaced, DiscussedProductInput[] ProductsDiscussed,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, DateTimeOffset ReadOnlyAfterUtc,
    PostMeetingLogEditDto[] Edits);

internal sealed record MeetingLogViewDto(
    Guid MeetingId, string WholesalerName, string RetailerName, DateTimeOffset ProposedStartUtc,
    int DurationMinutes, MeetingStatus Status, bool CanEdit, DateTimeOffset? ReadOnlyAfterUtc,
    bool PromptReschedule, PostMeetingLogDto? Log, ReferencedProductInfo[] WholesalerProducts);

internal sealed record MeetingsViewDto(
    MeetingSummaryDto[] Items,
    bool HasActiveAffiliation,
    MeetingWholesalerOption[] AffiliatedWholesalers);

internal sealed record MeetingConflictDto(
    Guid Id, string WholesalerName, string RetailerName, DateTimeOffset StartUtc, int DurationMinutes);

internal sealed record SendMeetingRequestInput(
    Guid WholesalerBusinessId,
    Guid RetailerBusinessId,
    DateTimeOffset? ProposedStartUtc,
    int DurationMinutes,
    string? LocationType,
    string? Agenda,
    Guid[]? ProductIds = null,
    bool ConfirmConflict = false);

internal sealed record CancelMeetingInput(string? Reason = null);

internal sealed record AcceptMeetingInput(bool ConfirmConflict = false);

internal sealed record DeclineMeetingInput(string? Reason = null);

internal sealed record RescheduleMeetingInput(DateTimeOffset? ProposedStartUtc, int? DurationMinutes = null, string? Note = null);

internal sealed record BriefingRetailerProfileDto(
    string Name, string Place, string AddressLine1, string? AddressLine2,
    string? Postcode, string ContactEmail, string? Phone, DateTimeOffset JoinedAtUtc);

internal sealed record BriefingTeamLogDto(
    Guid Id, string AuthorFirstName, string AuthorRole,
    MeetingAttendanceOutcome AttendanceOutcome, MeetingOverallResult OverallResult,
    string? Notes, bool OrderPlaced, DateTimeOffset CreatedAtUtc);

internal sealed record BriefingOpportunityDto(
    Guid Id, OpportunityStage Stage, DateTimeOffset LastActivityAtUtc);

internal sealed record MeetingBriefingDto(
    Guid MeetingId, string WholesalerName, DateTimeOffset ProposedStartUtc, int DurationMinutes,
    MeetingLocationType LocationType, string Agenda, MeetingStatus Status,
    BriefingRetailerProfileDto RetailerProfile,
    RetailerOrderHistoryItem[] PurchaseHistory,
    BriefingTeamLogDto[] TeamLogs,
    BriefingOpportunityDto[] OpenOpportunities,
    MeetingProductRefDto[] ProductReferences,
    bool IsNewProspect,
    string? PrivatePrepNotes);

internal sealed record SavePrivateNotesInput(string? Notes);

internal sealed record SendProductOutreachInput(
    Guid WholesalerBusinessId,
    Guid RetailerBusinessId,
    Guid ProductId,
    string? Note = null);

internal sealed record ProductOutreachDto(
    Guid Id,
    Guid WholesalerBusinessId,
    string WholesalerName,
    Guid RetailerBusinessId,
    string RetailerName,
    Guid SalespersonMemberId,
    string SalespersonName,
    Guid ProductId,
    string ProductName,
    Guid? ImageId,
    decimal? RetailerUnitPrice,
    bool IsAvailable,
    string? Note,
    DateTimeOffset SentAtUtc);

/// <summary>Structured Salesperson-to-Retailer meeting requests scoped to a single represented Wholesaler.</summary>
internal sealed class Meetings(
    CommerceDbContext db,
    IMemberDirectory members,
    ICatalogueDirectory catalogue,
    IOrderingDirectory ordering,
    AlertSender<CommerceDbContext> alerts,
    TimeProvider clock)
{
    public async Task<MeetingRetailerItem[]> FindRetailersAsync(
        Guid salespersonMemberId, string? query, CancellationToken token)
    {
        IQueryable<Business> businesses =
            from business in db.Businesses.AsNoTracking()
            join role in db.MemberRoles.AsNoTracking() on business.OwnerMemberId equals role.MemberId
            where role.Role == CommerceRole.Retailer
                  && business.IsComplete
                  && !business.IsHidden
                  && business.OwnerMemberId != salespersonMemberId
            select business;

        string trimmed = query?.Trim() ?? "";
        if (trimmed.Length > 0)
        {
            string pattern = $"%{EscapeLike(trimmed)}%";
            businesses = businesses.Where(b => EF.Functions.Like(b.Name, pattern, "\\"));
        }

        return await businesses
            .OrderBy(b => b.Name)
            .ThenBy(b => b.Id)
            .Take(50)
            .Select(b => new MeetingRetailerItem(b.Id, b.Name, b.Place))
            .ToArrayAsync(token);
    }

    public async Task<(bool Allowed, ReferencedProductInfo[] Products)> ListWholesalerProductsAsync(
        Guid salespersonMemberId, Guid wholesalerBusinessId, CancellationToken token)
    {
        bool affiliated = await HasActiveAffiliationAsync(salespersonMemberId, wholesalerBusinessId, token);
        if (!affiliated)
            return (false, []);
        return (true, await catalogue.ListWholesalerProductsAsync(wholesalerBusinessId, token));
    }

    public async Task<MeetingsViewDto> ListAsync(Guid memberId, CommerceRole activeRole, CancellationToken token)
    {
        bool isSalesperson = activeRole == CommerceRole.Salesperson;
        MeetingWholesalerOption[] affiliated = [];
        if (isSalesperson)
        {
            affiliated = await (
                from affiliation in db.Affiliations.AsNoTracking()
                join business in db.Businesses.AsNoTracking() on affiliation.BusinessId equals business.Id
                where affiliation.SalespersonMemberId == memberId
                      && affiliation.Status == AffiliationStatus.Accepted
                      && !business.IsHidden
                orderby business.Name, business.Id
                select new MeetingWholesalerOption(business.Id, business.Name, business.Place))
                .ToArrayAsync(token);
        }

        MeetingRequest[] rows = await db.MeetingRequests.AsNoTracking()
            .Include(m => m.ProductReferences)
            .Where(m => isSalesperson ? m.SalespersonMemberId == memberId : m.RetailerMemberId == memberId)
            .OrderByDescending(m => m.ProposedStartUtc)
            .ThenBy(m => m.Id)
            .Take(100)
            .AsSplitQuery()
            .ToArrayAsync(token);

        if (rows.Length == 0)
            return new MeetingsViewDto([], affiliated.Length > 0, affiliated);

        Guid[] businessIds = [.. rows.SelectMany(m => new[] { m.WholesalerBusinessId, m.RetailerBusinessId }).Distinct()];
        Guid[] salespersonIds = [.. rows.Select(m => m.SalespersonMemberId).Distinct()];
        Guid[] productIds = [.. rows.SelectMany(m => m.ProductReferences.Select(p => p.ProductId)).Distinct()];

        var businesses = await db.Businesses.AsNoTracking()
            .Where(b => businessIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Name, b.Place })
            .ToDictionaryAsync(b => b.Id, token);
        Dictionary<Guid, string> salespersonNames = await members.FindNamesAsync(salespersonIds, token);
        Dictionary<Guid, bool> availability = await catalogue.FindProductAvailabilityAsync(productIds, token);

        var confirmed = isSalesperson
            ? rows.Where(m => m.Status == MeetingStatus.Confirmed)
                .Select(m => new { m.Id, m.WholesalerBusinessId, m.RetailerBusinessId, m.ProposedStartUtc, m.DurationMinutes })
                .ToArray()
            : [];

        MeetingSummaryDto[] items =
        [
            .. rows.Select(m =>
            {
                var wholesaler = businesses.GetValueOrDefault(m.WholesalerBusinessId);
                var retailer = businesses.GetValueOrDefault(m.RetailerBusinessId);
                string retailerPlace = retailer?.Place ?? "";
                bool proposedByOther = m.ProposedByMemberId != memberId;
                MeetingConflictDto[]? conflicts = null;
                if (isSalesperson && (m.Status == MeetingStatus.Pending || (m.Status == MeetingStatus.Rescheduling && proposedByOther)))
                {
                    DateTimeOffset end = m.ProposedStartUtc.AddMinutes(m.DurationMinutes);
                    var hits = confirmed
                        .Where(c => c.Id != m.Id && c.ProposedStartUtc < end && c.ProposedStartUtc.AddMinutes(c.DurationMinutes) > m.ProposedStartUtc)
                        .Select(c => new MeetingConflictDto(
                            c.Id,
                            businesses.GetValueOrDefault(c.WholesalerBusinessId)?.Name ?? "Wholesaler",
                            businesses.GetValueOrDefault(c.RetailerBusinessId)?.Name ?? "Retailer",
                            c.ProposedStartUtc,
                            c.DurationMinutes))
                        .ToArray();
                    if (hits.Length > 0)
                        conflicts = hits;
                }
                return new MeetingSummaryDto(
                    m.Id,
                    m.SalespersonMemberId,
                    salespersonNames.GetValueOrDefault(m.SalespersonMemberId) ?? "Salesperson",
                    m.WholesalerBusinessId,
                    wholesaler?.Name ?? "Wholesaler",
                    m.RetailerBusinessId,
                    retailer?.Name ?? "Retailer",
                    retailerPlace,
                    m.ProposedStartUtc,
                    m.DurationMinutes,
                    m.LocationType,
                    m.Agenda,
                    m.Status,
                    m.RescheduleRoundCount,
                    proposedByOther,
                    m.CancelReason,
                    m.DeclineReason,
                    m.CreatedAtUtc,
                    [.. m.ProductReferences.OrderBy(p => p.Position)
                        .Select(p => new MeetingProductRefDto(
                            p.ProductId, p.ProductName, p.ImageId, p.RetailerUnitPrice,
                            availability.GetValueOrDefault(p.ProductId)))],
                    RegionOf(retailerPlace),
                    RetailerColorIndex(m.RetailerBusinessId),
                    conflicts is { Length: > 0 },
                    conflicts);
            })
        ];

        return new MeetingsViewDto(items, affiliated.Length > 0, affiliated);
    }

    public async Task<IResult> SendAsync(
        Guid salespersonMemberId, SendMeetingRequestInput input, CancellationToken token)
    {
        if (input.WholesalerBusinessId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["wholesalerBusinessId"] = ["Choose the wholesaler you are representing."]
            });
        }

        if (!await HasActiveAffiliationAsync(salespersonMemberId, input.WholesalerBusinessId, token))
            return Results.Forbid();

        DateTimeOffset now = clock.GetUtcNow();
        Dictionary<string, string[]> errors = [];
        if (input.RetailerBusinessId == Guid.Empty)
            errors["retailerBusinessId"] = ["Choose a retailer."];
        if (input.ProposedStartUtc is not { } start || start <= now)
            errors["proposedStartUtc"] = ["Choose a future date and time."];
        if (input.DurationMinutes is < MeetingRequest.MinDurationMinutes or > MeetingRequest.MaxDurationMinutes)
            errors["durationMinutes"] = [$"Choose a duration between {MeetingRequest.MinDurationMinutes} and {MeetingRequest.MaxDurationMinutes} minutes."];
        if (!Enum.TryParse<MeetingLocationType>(input.LocationType, ignoreCase: true, out var locationType) ||
            !Enum.IsDefined(locationType))
            errors["locationType"] = ["Choose InPerson or Virtual."];
        string? agenda = string.IsNullOrWhiteSpace(input.Agenda) ? null : input.Agenda.Trim();
        if (agenda is null || agenda.Length > MeetingRequest.AgendaMaxLength)
            errors["agenda"] = [$"Enter an agenda summary of up to {MeetingRequest.AgendaMaxLength} characters."];

        Guid[] productIds = [.. (input.ProductIds ?? []).Where(id => id != Guid.Empty).Distinct()];
        if (productIds.Length > MeetingRequest.MaxProductReferences)
            errors["productIds"] = [$"Attach up to {MeetingRequest.MaxProductReferences} product references."];

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var wholesaler = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == input.WholesalerBusinessId && !b.IsHidden)
            .Select(b => new { b.Id, b.Name })
            .SingleOrDefaultAsync(token);
        if (wholesaler is null)
            return Results.NotFound();

        var retailer = await (
            from business in db.Businesses.AsNoTracking()
            join role in db.MemberRoles.AsNoTracking() on business.OwnerMemberId equals role.MemberId
            where business.Id == input.RetailerBusinessId
                  && role.Role == CommerceRole.Retailer
                  && business.IsComplete
                  && !business.IsHidden
            select new { business.Id, business.Name, business.OwnerMemberId })
            .SingleOrDefaultAsync(token);
        if (retailer is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["retailerBusinessId"] = ["Choose an active retailer."]
            });
        }
        if (retailer.OwnerMemberId == salespersonMemberId)
            return Results.Conflict();
        if (await members.FindAsync(retailer.OwnerMemberId, token) is not { IsSuspended: false })
            return Results.NotFound();

        ReferencedProductInfo[] products = [];
        if (productIds.Length > 0)
        {
            products = await catalogue.FindWholesalerProductsAsync(input.WholesalerBusinessId, productIds, token);
            if (products.Length != productIds.Length)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["productIds"] = ["Referenced products must be active items from the selected wholesaler's catalogue."]
                });
            }
        }

        DateTimeOffset proposedStart = input.ProposedStartUtc!.Value;
        MeetingConflictDto[] conflicts = await FindConfirmedConflictsAsync(
            salespersonMemberId, proposedStart, input.DurationMinutes, excludeId: null, token);
        if (conflicts.Length > 0 && !input.ConfirmConflict)
        {
            return Results.Conflict(new
            {
                conflict = true,
                message = "This time overlaps an existing confirmed meeting on your calendar.",
                conflictingMeetings = conflicts
            });
        }

        Guid meetingId = Guid.NewGuid();
        var meeting = new MeetingRequest
        {
            Id = meetingId,
            SalespersonMemberId = salespersonMemberId,
            WholesalerBusinessId = wholesaler.Id,
            RetailerBusinessId = retailer.Id,
            RetailerMemberId = retailer.OwnerMemberId,
            ProposedStartUtc = proposedStart,
            DurationMinutes = input.DurationMinutes,
            LocationType = locationType,
            Agenda = agenda!,
            Status = MeetingStatus.Pending,
            RescheduleRoundCount = 0,
            ProposedByMemberId = salespersonMemberId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        for (int i = 0; i < products.Length; i++)
        {
            ReferencedProductInfo p = products[i];
            meeting.ProductReferences.Add(new MeetingProductReference
            {
                MeetingRequestId = meetingId,
                ProductId = p.Id,
                Position = i,
                ProductName = p.Name,
                ImageId = p.ImageId,
                RetailerUnitPrice = p.RetailerUnitPrice
            });
        }

        db.MeetingRequests.Add(meeting);
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = retailer.OwnerMemberId,
            Kind = AlertKind.MeetingRequested,
            SubjectId = meetingId,
            Title = Truncate(wholesaler.Name, OutgoingAlert.DefaultTitleLimit),
            ActorId = salespersonMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);

        return Results.Created($"/api/v1/meetings/{meetingId}", new { id = meetingId, status = meeting.Status.ToString() });
    }

    public async Task<IResult> CancelAsync(
        Guid id, Guid salespersonMemberId, CancelMeetingInput? input, CancellationToken token)
    {
        string? reason = string.IsNullOrWhiteSpace(input?.Reason) ? null : input.Reason.Trim();
        if (reason?.Length > MeetingRequest.ReasonMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = [$"Use up to {MeetingRequest.ReasonMaxLength} characters for a reason."]
            });
        }

        MeetingRequest? meeting = await db.MeetingRequests.SingleOrDefaultAsync(m => m.Id == id, token);
        if (meeting is null)
            return Results.NotFound();
        if (meeting.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();
        if (meeting.Status is not (MeetingStatus.Pending or MeetingStatus.Rescheduling))
            return Results.Conflict();

        string wholesalerName = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.WholesalerBusinessId)
            .Select(b => b.Name)
            .SingleOrDefaultAsync(token) ?? "Wholesaler";

        DateTimeOffset now = clock.GetUtcNow();
        meeting.Status = MeetingStatus.Cancelled;
        meeting.CancelReason = reason;
        meeting.CancelledAtUtc = now;
        meeting.UpdatedAtUtc = now;
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = meeting.RetailerMemberId,
            Kind = AlertKind.MeetingCancelled,
            SubjectId = meeting.Id,
            Title = Truncate(wholesalerName, OutgoingAlert.DefaultTitleLimit),
            ActorId = salespersonMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);
        return Results.NoContent();
    }

    public async Task<IResult> AcceptAsync(
        Guid id, Guid actorMemberId, CommerceRole activeRole, AcceptMeetingInput? input, CancellationToken token)
    {
        MeetingRequest? meeting = await db.MeetingRequests.SingleOrDefaultAsync(m => m.Id == id, token);
        if (meeting is null)
            return Results.NotFound();

        bool isRetailer = activeRole == CommerceRole.Retailer;
        bool isSalesperson = activeRole == CommerceRole.Salesperson;
        if (isRetailer && meeting.RetailerMemberId != actorMemberId)
            return Results.Forbid();
        if (isSalesperson && meeting.SalespersonMemberId != actorMemberId)
            return Results.Forbid();

        bool allowed = isRetailer
            ? meeting.Status == MeetingStatus.Pending ||
              (meeting.Status == MeetingStatus.Rescheduling && meeting.ProposedByMemberId != actorMemberId)
            : isSalesperson && meeting.Status == MeetingStatus.Rescheduling && meeting.ProposedByMemberId != actorMemberId;
        if (!allowed)
            return Results.Conflict();

        if (isSalesperson && !(input?.ConfirmConflict ?? false))
        {
            MeetingConflictDto[] conflicts = await FindConfirmedConflictsAsync(
                actorMemberId, meeting.ProposedStartUtc, meeting.DurationMinutes, excludeId: meeting.Id, token);
            if (conflicts.Length > 0)
            {
                return Results.Conflict(new
                {
                    conflict = true,
                    message = "This proposed time overlaps an existing confirmed meeting on your calendar.",
                    conflictingMeetings = conflicts
                });
            }
        }

        string wholesalerName = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.WholesalerBusinessId)
            .Select(b => b.Name)
            .SingleOrDefaultAsync(token) ?? "Wholesaler";

        DateTimeOffset now = clock.GetUtcNow();
        meeting.Status = MeetingStatus.Confirmed;
        meeting.ConfirmedAtUtc = now;
        meeting.UpdatedAtUtc = now;

        Guid recipientId = isRetailer ? meeting.SalespersonMemberId : meeting.RetailerMemberId;
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = recipientId,
            Kind = AlertKind.MeetingAccepted,
            SubjectId = meeting.Id,
            Title = Truncate(wholesalerName, OutgoingAlert.DefaultTitleLimit),
            ActorId = actorMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);
        return Results.NoContent();
    }

    public async Task<IResult> DeclineAsync(
        Guid id, Guid retailerMemberId, DeclineMeetingInput? input, CancellationToken token)
    {
        string? reason = string.IsNullOrWhiteSpace(input?.Reason) ? null : input.Reason.Trim();
        if (reason?.Length > MeetingRequest.ReasonMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = [$"Use up to {MeetingRequest.ReasonMaxLength} characters for a reason."]
            });
        }

        MeetingRequest? meeting = await db.MeetingRequests.SingleOrDefaultAsync(m => m.Id == id, token);
        if (meeting is null)
            return Results.NotFound();
        if (meeting.RetailerMemberId != retailerMemberId)
            return Results.Forbid();
        if (meeting.Status is not (MeetingStatus.Pending or MeetingStatus.Rescheduling))
            return Results.Conflict();

        string wholesalerName = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.WholesalerBusinessId)
            .Select(b => b.Name)
            .SingleOrDefaultAsync(token) ?? "Wholesaler";

        DateTimeOffset now = clock.GetUtcNow();
        meeting.Status = MeetingStatus.Declined;
        meeting.DeclineReason = reason;
        meeting.UpdatedAtUtc = now;

        string alertTitle = reason is null
            ? wholesalerName
            : $"{wholesalerName}: {reason}";
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = meeting.SalespersonMemberId,
            Kind = AlertKind.MeetingDeclined,
            SubjectId = meeting.Id,
            Title = Truncate(alertTitle, OutgoingAlert.DefaultTitleLimit),
            ActorId = retailerMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);
        return Results.NoContent();
    }

    public async Task<IResult> RescheduleAsync(
        Guid id, Guid actorMemberId, CommerceRole activeRole, RescheduleMeetingInput input, CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        Dictionary<string, string[]> errors = [];
        if (input.ProposedStartUtc is not { } proposedStart || proposedStart <= now)
            errors["proposedStartUtc"] = ["Choose a future date and time."];
        if (input.DurationMinutes is { } dur && dur is < MeetingRequest.MinDurationMinutes or > MeetingRequest.MaxDurationMinutes)
            errors["durationMinutes"] = [$"Choose a duration between {MeetingRequest.MinDurationMinutes} and {MeetingRequest.MaxDurationMinutes} minutes."];
        if (input.Note is { Length: > MeetingRequest.ReasonMaxLength })
            errors["note"] = [$"Use up to {MeetingRequest.ReasonMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        MeetingRequest? meeting = await db.MeetingRequests.SingleOrDefaultAsync(m => m.Id == id, token);
        if (meeting is null)
            return Results.NotFound();

        bool isRetailer = activeRole == CommerceRole.Retailer;
        bool isSalesperson = activeRole == CommerceRole.Salesperson;
        if (isRetailer && meeting.RetailerMemberId != actorMemberId)
            return Results.Forbid();
        if (isSalesperson && meeting.SalespersonMemberId != actorMemberId)
            return Results.Forbid();

        bool allowed = isRetailer
            ? meeting.Status == MeetingStatus.Pending ||
              (meeting.Status == MeetingStatus.Rescheduling && meeting.ProposedByMemberId != actorMemberId)
            : isSalesperson && meeting.Status == MeetingStatus.Rescheduling && meeting.ProposedByMemberId != actorMemberId;
        if (!allowed)
            return Results.Conflict();

        string wholesalerName = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.WholesalerBusinessId)
            .Select(b => b.Name)
            .SingleOrDefaultAsync(token) ?? "Wholesaler";

        meeting.RescheduleRoundCount++;
        meeting.UpdatedAtUtc = now;

        if (meeting.RescheduleRoundCount > MeetingRequest.MaxRescheduleRounds)
        {
            meeting.RescheduleRoundCount = MeetingRequest.MaxRescheduleRounds;
            meeting.Status = MeetingStatus.Expired;
            meeting.ExpiredAtUtc = now;
            foreach (Guid recipientId in new[] { meeting.SalespersonMemberId, meeting.RetailerMemberId })
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = recipientId,
                    Kind = AlertKind.MeetingExpired,
                    SubjectId = meeting.Id,
                    Title = Truncate(wholesalerName, OutgoingAlert.DefaultTitleLimit),
                    CreatedAtUtc = now
                });
            }
            await db.SaveChangesAsync(token);
            await alerts.DeliverAsync(token);
            return Results.Ok(new { status = meeting.Status.ToString(), rescheduleRoundCount = meeting.RescheduleRoundCount });
        }

        meeting.ProposedStartUtc = input.ProposedStartUtc!.Value;
        if (input.DurationMinutes is { } duration)
            meeting.DurationMinutes = duration;
        meeting.ProposedByMemberId = actorMemberId;
        meeting.Status = MeetingStatus.Rescheduling;

        Guid otherParty = isRetailer ? meeting.SalespersonMemberId : meeting.RetailerMemberId;
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = otherParty,
            Kind = AlertKind.MeetingRescheduled,
            SubjectId = meeting.Id,
            Title = Truncate(wholesalerName, OutgoingAlert.DefaultTitleLimit),
            ActorId = actorMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);
        return Results.Ok(new { status = meeting.Status.ToString(), rescheduleRoundCount = meeting.RescheduleRoundCount });
    }

    public async Task ExpirePendingAsync(CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset cutoff = now.AddDays(-MeetingRequest.PendingExpiryDays);
        MeetingRequest[] stale = await db.MeetingRequests
            .Where(m => (m.Status == MeetingStatus.Pending && m.CreatedAtUtc <= cutoff) ||
                        (m.Status == MeetingStatus.Rescheduling && m.UpdatedAtUtc <= cutoff))
            .OrderBy(m => m.CreatedAtUtc)
            .Take(200)
            .ToArrayAsync(token);
        if (stale.Length == 0)
            return;

        Guid[] wholesalerIds = [.. stale.Select(m => m.WholesalerBusinessId).Distinct()];
        Dictionary<Guid, string> names = await db.Businesses.AsNoTracking()
            .Where(b => wholesalerIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, token);

        foreach (MeetingRequest meeting in stale)
        {
            meeting.Status = MeetingStatus.Expired;
            meeting.ExpiredAtUtc = now;
            meeting.UpdatedAtUtc = now;
            string title = Truncate(names.GetValueOrDefault(meeting.WholesalerBusinessId) ?? "Wholesaler", OutgoingAlert.DefaultTitleLimit);
            foreach (Guid recipientId in new[] { meeting.SalespersonMemberId, meeting.RetailerMemberId })
            {
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = recipientId,
                    Kind = AlertKind.MeetingExpired,
                    SubjectId = meeting.Id,
                    Title = title,
                    CreatedAtUtc = now
                });
            }
        }
        await db.SaveChangesAsync(token);
    }

    public async Task<SalespersonCalendarDto> GetCalendarAsync(
        Guid salespersonMemberId, string? view, DateOnly? date, string? region, CancellationToken token)
    {
        bool isMonth = string.Equals(view, "month", StringComparison.OrdinalIgnoreCase);
        string normalizedView = isMonth ? "month" : "week";
        DateOnly anchor = date ?? Ireland.Today(clock);
        DateOnly startDate = isMonth
            ? new DateOnly(anchor.Year, anchor.Month, 1)
            : StartOfIsoWeek(anchor);
        DateOnly endDate = isMonth
            ? startDate.AddMonths(1).AddDays(-1)
            : startDate.AddDays(6);

        DateTimeOffset windowStart = Ireland.StartOf(startDate);
        DateTimeOffset windowEnd = Ireland.StartOf(endDate.AddDays(1));

        MeetingStatus[] visibleStatuses =
        [
            MeetingStatus.Pending,
            MeetingStatus.Rescheduling,
            MeetingStatus.Confirmed,
            MeetingStatus.AwaitingLog,
            MeetingStatus.Completed
        ];
        MeetingRequest[] rows = await db.MeetingRequests.AsNoTracking()
            .Where(m => m.SalespersonMemberId == salespersonMemberId
                        && visibleStatuses.Contains(m.Status)
                        && m.ProposedStartUtc >= windowStart
                        && m.ProposedStartUtc < windowEnd)
            .OrderBy(m => m.ProposedStartUtc)
            .ThenBy(m => m.Id)
            .ToArrayAsync(token);

        SalespersonCalendarEntry[] entryRows = await db.SalespersonCalendarEntries.AsNoTracking()
            .Where(e => e.SalespersonMemberId == salespersonMemberId
                        && e.StartUtc >= windowStart
                        && e.StartUtc < windowEnd)
            .OrderBy(e => e.StartUtc)
            .ThenBy(e => e.Id)
            .ToArrayAsync(token);

        Guid[] businessIds =
        [
            .. rows.SelectMany(m => new[] { m.WholesalerBusinessId, m.RetailerBusinessId })
                .Concat(entryRows.Where(e => e.WholesalerBusinessId.HasValue).Select(e => e.WholesalerBusinessId!.Value))
                .Distinct()
        ];
        var businesses = businessIds.Length == 0
            ? []
            : await db.Businesses.AsNoTracking()
                .Where(b => businessIds.Contains(b.Id))
                .Select(b => new { b.Id, b.Name, b.Place })
                .ToDictionaryAsync(b => b.Id, token);

        var mapped = rows.Select(m =>
        {
            var wholesaler = businesses.GetValueOrDefault(m.WholesalerBusinessId);
            var retailer = businesses.GetValueOrDefault(m.RetailerBusinessId);
            string retailerPlace = retailer?.Place ?? "";
            return new
            {
                Meeting = m,
                WholesalerName = wholesaler?.Name ?? "Wholesaler",
                RetailerName = retailer?.Name ?? "Retailer",
                RetailerPlace = retailerPlace,
                Region = RegionOf(retailerPlace),
                Day = Ireland.Day(m.ProposedStartUtc)
            };
        }).ToArray();

        string[] availableRegions =
        [
            .. mapped.Select(x => x.Region)
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
        ];

        string? normalizedRegion = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
        var filtered = normalizedRegion is null
            ? mapped
            : [.. mapped.Where(x =>
                string.Equals(x.Region, normalizedRegion, StringComparison.OrdinalIgnoreCase) ||
                x.RetailerPlace.Contains(normalizedRegion, StringComparison.OrdinalIgnoreCase))];

        var confirmedRows = mapped.Where(x => x.Meeting.Status == MeetingStatus.Confirmed).ToArray();
        TerritoryGroupDto[] territoryGroups =
        [
            .. filtered
                .Where(x => x.Meeting.Status == MeetingStatus.Confirmed && !string.IsNullOrWhiteSpace(x.Region))
                .GroupBy(x => (Week: StartOfIsoWeek(x.Day), Region: x.Region))
                .Where(g => g.Count() >= 2)
                .OrderBy(g => g.Key.Week)
                .ThenBy(g => g.Key.Region, StringComparer.OrdinalIgnoreCase)
                .Select(g => new TerritoryGroupDto(
                    g.Key.Region,
                    g.Key.Week,
                    g.Count(),
                    [.. g.Select(x => x.Meeting.Id)]))
        ];
        HashSet<Guid> territoryMeetingIds = [.. territoryGroups.SelectMany(g => g.MeetingIds)];

        CalendarMeetingItemDto[] meetings =
        [
            .. filtered.Select(x =>
            {
                bool proposedByOther = x.Meeting.ProposedByMemberId != salespersonMemberId;
                DateTimeOffset end = x.Meeting.ProposedStartUtc.AddMinutes(x.Meeting.DurationMinutes);
                bool hasConflict = (x.Meeting.Status == MeetingStatus.Pending || (x.Meeting.Status == MeetingStatus.Rescheduling && proposedByOther)) &&
                    confirmedRows.Any(c => c.Meeting.Id != x.Meeting.Id &&
                                           c.Meeting.ProposedStartUtc < end &&
                                           c.Meeting.ProposedStartUtc.AddMinutes(c.Meeting.DurationMinutes) > x.Meeting.ProposedStartUtc);
                return new CalendarMeetingItemDto(
                    x.Meeting.Id,
                    x.Meeting.WholesalerBusinessId,
                    x.WholesalerName,
                    x.Meeting.RetailerBusinessId,
                    x.RetailerName,
                    x.RetailerPlace,
                    x.Region,
                    RetailerColorIndex(x.Meeting.RetailerBusinessId),
                    x.Meeting.ProposedStartUtc,
                    x.Meeting.DurationMinutes,
                    x.Meeting.LocationType,
                    x.Meeting.Agenda,
                    x.Meeting.Status,
                    proposedByOther,
                    hasConflict,
                    territoryMeetingIds.Contains(x.Meeting.Id),
                    x.Day);
            })
        ];

        CalendarEntryDto[] entries =
        [
            .. entryRows.Select(e => new CalendarEntryDto(
                e.Id,
                e.Kind,
                e.Title,
                e.Notes,
                e.StartUtc,
                e.DurationMinutes,
                e.WholesalerBusinessId,
                e.WholesalerBusinessId is { } wid ? businesses.GetValueOrDefault(wid)?.Name : null,
                e.RelatedMeetingId,
                e.Region,
                e.IsCompleted))
        ];

        return new SalespersonCalendarDto(
            normalizedView,
            anchor,
            startDate,
            endDate,
            normalizedRegion,
            availableRegions,
            meetings,
            entries,
            territoryGroups);
    }

    public async Task<IResult> CreateBlockedTimeAsync(
        Guid salespersonMemberId, CreateBlockedTimeInput input, CancellationToken token)
    {
        Dictionary<string, string[]> errors = [];
        string? title = string.IsNullOrWhiteSpace(input.Title) ? null : input.Title.Trim();
        if (title is null || title.Length > SalespersonCalendarEntry.TitleMaxLength)
            errors["title"] = [$"Enter a title of up to {SalespersonCalendarEntry.TitleMaxLength} characters."];
        if (input.StartUtc is null)
            errors["startUtc"] = ["Choose a date and time."];
        if (input.DurationMinutes is < SalespersonCalendarEntry.MinDurationMinutes or > SalespersonCalendarEntry.MaxDurationMinutes)
            errors["durationMinutes"] = [$"Choose a duration between {SalespersonCalendarEntry.MinDurationMinutes} and {SalespersonCalendarEntry.MaxDurationMinutes} minutes."];
        string? notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes?.Length > SalespersonCalendarEntry.NotesMaxLength)
            errors["notes"] = [$"Use up to {SalespersonCalendarEntry.NotesMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var entry = new SalespersonCalendarEntry
        {
            Id = Guid.NewGuid(),
            SalespersonMemberId = salespersonMemberId,
            Kind = CalendarEntryKind.BlockedTime,
            Title = title!,
            Notes = notes,
            StartUtc = input.StartUtc!.Value,
            DurationMinutes = input.DurationMinutes,
            CreatedAtUtc = clock.GetUtcNow()
        };
        db.SalespersonCalendarEntries.Add(entry);
        await db.SaveChangesAsync(token);
        return Results.Created($"/api/v1/meetings/blocked-time/{entry.Id}", new { id = entry.Id });
    }

    public async Task<IResult> DeleteBlockedTimeAsync(Guid id, Guid salespersonMemberId, CancellationToken token)
    {
        SalespersonCalendarEntry? entry = await db.SalespersonCalendarEntries.SingleOrDefaultAsync(e => e.Id == id, token);
        if (entry is null)
            return Results.NotFound();
        if (entry.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        db.SalespersonCalendarEntries.Remove(entry);
        await db.SaveChangesAsync(token);
        return Results.NoContent();
    }

    internal static string RegionOf(string place)
    {
        if (string.IsNullOrWhiteSpace(place))
            return "";
        var (_, county) = DeliveryEndpoints.SplitPlace(place);
        return county ?? place.Trim();
    }

    internal static int RetailerColorIndex(Guid retailerBusinessId)
    {
        int raw = BitConverter.ToInt32(retailerBusinessId.ToByteArray(), 0);
        return ((raw % 8) + 8) % 8;
    }

    private static DateOnly StartOfIsoWeek(DateOnly date)
    {
        int diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-diff);
    }

    public async Task CheckElapsedMeetingsAsync(CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        MeetingRequest[] confirmed = await db.MeetingRequests
            .Where(m => m.Status == MeetingStatus.Confirmed && m.ProposedStartUtc <= now)
            .OrderBy(m => m.ProposedStartUtc)
            .Take(200)
            .ToArrayAsync(token);

        bool changed = false;
        foreach (MeetingRequest meeting in confirmed)
        {
            DateTimeOffset endsAt = meeting.ProposedStartUtc.AddMinutes(meeting.DurationMinutes);
            if (endsAt <= now)
            {
                meeting.Status = MeetingStatus.AwaitingLog;
                meeting.AwaitingLogSinceUtc = endsAt;
                meeting.UpdatedAtUtc = now;
                changed = true;
            }
        }

        DateTimeOffset reminderCutoff = now.AddHours(-PostMeetingLog.ReminderAfterHours);
        MeetingRequest[] needsReminder = await db.MeetingRequests
            .Where(m => m.Status == MeetingStatus.AwaitingLog &&
                        m.AwaitingLogSinceUtc != null &&
                        m.AwaitingLogSinceUtc <= reminderCutoff &&
                        m.LogReminderSentAtUtc == null)
            .OrderBy(m => m.AwaitingLogSinceUtc)
            .Take(200)
            .ToArrayAsync(token);

        if (needsReminder.Length > 0)
        {
            Guid[] businessIds = [.. needsReminder.Select(m => m.RetailerBusinessId).Distinct()];
            Dictionary<Guid, string> retailerNames = await db.Businesses.AsNoTracking()
                .Where(b => businessIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, b => b.Name, token);
            foreach (MeetingRequest meeting in needsReminder)
            {
                meeting.LogReminderSentAtUtc = now;
                db.OutgoingAlerts.Add(new OutgoingAlert
                {
                    MemberId = meeting.SalespersonMemberId,
                    Kind = AlertKind.MeetingLogReminder,
                    SubjectId = meeting.Id,
                    Title = Truncate(retailerNames.GetValueOrDefault(meeting.RetailerBusinessId) ?? "Retailer", OutgoingAlert.DefaultTitleLimit),
                    CreatedAtUtc = now
                });
                changed = true;
            }
        }

        if (changed)
            await db.SaveChangesAsync(token);
    }

    public async Task<IResult> GetLogAsync(Guid meetingId, Guid salespersonMemberId, CancellationToken token)
    {
        MeetingRequest? meeting = await db.MeetingRequests.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == meetingId, token);
        if (meeting is null)
            return Results.NotFound();
        if (meeting.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        var businesses = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.WholesalerBusinessId || b.Id == meeting.RetailerBusinessId)
            .ToDictionaryAsync(b => b.Id, b => b.Name, token);

        PostMeetingLog? log = await db.PostMeetingLogs.AsNoTracking()
            .Include(l => l.Edits)
            .SingleOrDefaultAsync(l => l.MeetingRequestId == meetingId, token);

        DateTimeOffset now = clock.GetUtcNow();
        bool canEdit = log is null
            ? meeting.Status is MeetingStatus.AwaitingLog or MeetingStatus.Completed ||
              (meeting.Status == MeetingStatus.Confirmed && meeting.ProposedStartUtc.AddMinutes(meeting.DurationMinutes) <= now)
            : now < log.ReadOnlyAfterUtc;

        PostMeetingLogDto? logDto = log is null
            ? null
            : new PostMeetingLogDto(
                log.Id,
                log.AttendanceOutcome,
                log.OverallResult,
                log.Notes,
                log.OrderPlaced,
                DeserializeDiscussed(log.ProductsDiscussedJson),
                log.CreatedAtUtc,
                log.UpdatedAtUtc,
                log.ReadOnlyAfterUtc,
                [.. log.Edits.OrderByDescending(e => e.EditedAtUtc)
                    .Select(e => new PostMeetingLogEditDto(
                        e.Id, e.EditedAtUtc, e.ChangedFields,
                        e.PreviousAttendanceOutcome, e.PreviousOverallResult,
                        e.PreviousNotes, e.PreviousOrderPlaced))]);

        ReferencedProductInfo[] products = await catalogue.ListWholesalerProductsAsync(meeting.WholesalerBusinessId, token);
        return Results.Ok(new MeetingLogViewDto(
            meeting.Id,
            businesses.GetValueOrDefault(meeting.WholesalerBusinessId) ?? "Wholesaler",
            businesses.GetValueOrDefault(meeting.RetailerBusinessId) ?? "Retailer",
            meeting.ProposedStartUtc,
            meeting.DurationMinutes,
            meeting.Status,
            canEdit,
            log?.ReadOnlyAfterUtc,
            log?.AttendanceOutcome == MeetingAttendanceOutcome.NoShow,
            logDto,
            products));
    }

    public async Task<IResult> SaveLogAsync(
        Guid meetingId, Guid salespersonMemberId, SavePostMeetingLogInput input, CancellationToken token)
    {
        Dictionary<string, string[]> errors = [];
        if (!Enum.TryParse<MeetingAttendanceOutcome>(input.AttendanceOutcome, ignoreCase: true, out var attendance) ||
            !Enum.IsDefined(attendance))
            errors["attendanceOutcome"] = ["Choose Completed, NoShow, or Cancelled."];
        if (!Enum.TryParse<MeetingOverallResult>(input.OverallResult, ignoreCase: true, out var overallResult) ||
            !Enum.IsDefined(overallResult))
            errors["overallResult"] = ["Choose Positive, Neutral, or Negative."];
        string? notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes?.Length > PostMeetingLog.NotesMaxLength)
            errors["notes"] = [$"Notes must be at most {PostMeetingLog.NotesMaxLength:N0} characters."];

        DiscussedProductInput[] discussed = input.ProductsDiscussed ?? [];
        foreach (DiscussedProductInput item in discussed)
        {
            if (!Enum.TryParse<ProductInterestLevel>(item.InterestLevel, ignoreCase: true, out var level) || !Enum.IsDefined(level))
            {
                errors["productsDiscussed"] = ["Choose Low, Medium, or High for product interest level."];
                break;
            }
        }

        string? productsJson = discussed.Length == 0 ? null : JsonSerializer.Serialize(discussed);
        if (productsJson?.Length > PostMeetingLog.ProductsJsonMaxLength)
            errors["productsDiscussed"] = ["Too many product discussion details."];

        FollowUpTaskInput[] tasks = input.FollowUpTasks ?? [];
        DateTimeOffset now = clock.GetUtcNow();
        foreach (FollowUpTaskInput task in tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Title) || task.Title.Trim().Length > SalespersonCalendarEntry.TitleMaxLength)
                errors["followUpTasks"] = [$"Each follow-up task needs a title of up to {SalespersonCalendarEntry.TitleMaxLength} characters."];
            else if (task.DueAtUtc is null || task.DueAtUtc <= now)
                errors["followUpTasks"] = ["Each follow-up task needs a future date and time."];
            else if (task.DurationMinutes is < SalespersonCalendarEntry.MinDurationMinutes or > SalespersonCalendarEntry.MaxDurationMinutes)
                errors["followUpTasks"] = [$"Task duration must be between {SalespersonCalendarEntry.MinDurationMinutes} and {SalespersonCalendarEntry.MaxDurationMinutes} minutes."];
        }
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        MeetingRequest? meeting = await db.MeetingRequests.SingleOrDefaultAsync(m => m.Id == meetingId, token);
        if (meeting is null)
            return Results.NotFound();
        if (meeting.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        PostMeetingLog? log = await db.PostMeetingLogs
            .Include(l => l.Edits)
            .SingleOrDefaultAsync(l => l.MeetingRequestId == meetingId, token);

        if (log is null)
        {
            bool eligible = meeting.Status == MeetingStatus.AwaitingLog ||
                            (meeting.Status == MeetingStatus.Confirmed && meeting.ProposedStartUtc.AddMinutes(meeting.DurationMinutes) <= now);
            if (!eligible)
                return Results.Conflict();

            log = new PostMeetingLog
            {
                Id = Guid.NewGuid(),
                MeetingRequestId = meeting.Id,
                WholesalerBusinessId = meeting.WholesalerBusinessId,
                RetailerBusinessId = meeting.RetailerBusinessId,
                SalespersonMemberId = salespersonMemberId,
                AttendanceOutcome = attendance,
                OverallResult = overallResult,
                Notes = notes,
                OrderPlaced = input.OrderPlaced,
                ProductsDiscussedJson = productsJson,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ReadOnlyAfterUtc = now.AddDays(PostMeetingLog.EditWindowDays)
            };
            db.PostMeetingLogs.Add(log);
            meeting.Status = MeetingStatus.Completed;
            meeting.UpdatedAtUtc = now;
        }
        else
        {
            if (now >= log.ReadOnlyAfterUtc)
                return Results.Conflict();

            List<string> changed = [];
            if (log.AttendanceOutcome != attendance) changed.Add(nameof(PostMeetingLog.AttendanceOutcome));
            if (log.OverallResult != overallResult) changed.Add(nameof(PostMeetingLog.OverallResult));
            if (log.Notes != notes) changed.Add(nameof(PostMeetingLog.Notes));
            if (log.OrderPlaced != input.OrderPlaced) changed.Add(nameof(PostMeetingLog.OrderPlaced));
            if (log.ProductsDiscussedJson != productsJson) changed.Add("ProductsDiscussed");

            if (changed.Count > 0)
            {
                db.PostMeetingLogEdits.Add(new PostMeetingLogEdit
                {
                    Id = Guid.NewGuid(),
                    PostMeetingLogId = log.Id,
                    EditedByMemberId = salespersonMemberId,
                    EditedAtUtc = now,
                    ChangedFields = Truncate(string.Join(", ", changed), PostMeetingLogEdit.ChangedFieldsMaxLength),
                    PreviousAttendanceOutcome = log.AttendanceOutcome,
                    PreviousOverallResult = log.OverallResult,
                    PreviousNotes = log.Notes,
                    PreviousOrderPlaced = log.OrderPlaced
                });
            }

            log.AttendanceOutcome = attendance;
            log.OverallResult = overallResult;
            log.Notes = notes;
            log.OrderPlaced = input.OrderPlaced;
            log.ProductsDiscussedJson = productsJson;
            log.UpdatedAtUtc = now;
        }

        foreach (FollowUpTaskInput task in tasks)
        {
            db.SalespersonCalendarEntries.Add(new SalespersonCalendarEntry
            {
                Id = Guid.NewGuid(),
                SalespersonMemberId = salespersonMemberId,
                Kind = CalendarEntryKind.FollowUpTask,
                Title = task.Title!.Trim(),
                Notes = string.IsNullOrWhiteSpace(task.Notes) ? null : task.Notes.Trim(),
                StartUtc = task.DueAtUtc!.Value,
                DurationMinutes = task.DurationMinutes,
                WholesalerBusinessId = meeting.WholesalerBusinessId,
                RelatedMeetingId = meeting.Id,
                CreatedAtUtc = now
            });
        }

        OpportunityStage nextStage = input.OrderPlaced
            ? OpportunityStage.OrderPlaced
            : attendance == MeetingAttendanceOutcome.Completed
                ? OpportunityStage.MeetingHeld
                : OpportunityStage.MeetingScheduled;

        SalesOpportunity? opportunity = await db.SalesOpportunities.SingleOrDefaultAsync(
            o => o.SalespersonMemberId == salespersonMemberId
                 && o.WholesalerBusinessId == meeting.WholesalerBusinessId
                 && o.RetailerBusinessId == meeting.RetailerBusinessId,
            token);
        if (opportunity is null)
        {
            opportunity = new SalesOpportunity
            {
                Id = Guid.NewGuid(),
                SalespersonMemberId = salespersonMemberId,
                WholesalerBusinessId = meeting.WholesalerBusinessId,
                RetailerBusinessId = meeting.RetailerBusinessId,
                Stage = nextStage,
                LastActivityAtUtc = now,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.SalesOpportunities.Add(opportunity);
        }
        else
        {
            opportunity.Stage = nextStage;
            opportunity.LastActivityAtUtc = now;
            opportunity.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(token);
        return Results.Ok(new
        {
            id = log.Id,
            attendanceOutcome = log.AttendanceOutcome.ToString(),
            overallResult = log.OverallResult.ToString(),
            canEdit = now < log.ReadOnlyAfterUtc,
            readOnlyAfterUtc = log.ReadOnlyAfterUtc,
            promptReschedule = log.AttendanceOutcome == MeetingAttendanceOutcome.NoShow,
            opportunityStage = opportunity.Stage.ToString(),
            followUpTasksCreated = tasks.Length,
            editCount = await db.PostMeetingLogEdits.CountAsync(e => e.PostMeetingLogId == log.Id, token)
        });
    }

    private static DiscussedProductInput[] DeserializeDiscussed(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<DiscussedProductInput[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<IResult> GetBriefingAsync(Guid meetingId, Guid salespersonMemberId, CancellationToken token)
    {
        MeetingRequest? meeting = await db.MeetingRequests.AsNoTracking()
            .Include(m => m.ProductReferences)
            .SingleOrDefaultAsync(m => m.Id == meetingId, token);
        if (meeting is null)
            return Results.NotFound();
        if (meeting.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();
        if (!await HasActiveAffiliationAsync(salespersonMemberId, meeting.WholesalerBusinessId, token))
            return Results.Forbid();
        if (meeting.Status is not (MeetingStatus.Confirmed or MeetingStatus.AwaitingLog or MeetingStatus.Completed))
            return Results.Conflict();

        string wholesalerName = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.WholesalerBusinessId)
            .Select(b => b.Name)
            .SingleOrDefaultAsync(token) ?? "Wholesaler";

        var retailer = await db.Businesses.AsNoTracking()
            .Where(b => b.Id == meeting.RetailerBusinessId)
            .Select(b => new BriefingRetailerProfileDto(
                b.Name, b.Place, b.AddressLine1, b.AddressLine2,
                b.Postcode, b.ContactEmail, b.Phone, b.CreatedAtUtc))
            .SingleOrDefaultAsync(token);
        if (retailer is null)
            return Results.NotFound();

        RetailerOrderHistoryItem[] purchaseHistory = await ordering.FindRetailerPurchaseHistoryAsync(
            meeting.WholesalerBusinessId, meeting.RetailerMemberId, token);

        var logs = await db.PostMeetingLogs.AsNoTracking()
            .Where(l => l.WholesalerBusinessId == meeting.WholesalerBusinessId
                        && l.RetailerBusinessId == meeting.RetailerBusinessId)
            .OrderByDescending(l => l.CreatedAtUtc)
            .Take(25)
            .Select(l => new
            {
                l.Id, l.SalespersonMemberId, l.AttendanceOutcome, l.OverallResult,
                l.Notes, l.OrderPlaced, l.CreatedAtUtc
            })
            .ToArrayAsync(token);

        Guid[] authorIds = [.. logs.Select(l => l.SalespersonMemberId).Distinct()];
        Dictionary<Guid, string> authorNames = authorIds.Length == 0
            ? []
            : await members.FindNamesAsync(authorIds, token);

        BriefingTeamLogDto[] teamLogs =
        [
            .. logs.Select(l => new BriefingTeamLogDto(
                l.Id,
                FirstNameOf(authorNames.GetValueOrDefault(l.SalespersonMemberId)),
                "Salesperson",
                l.AttendanceOutcome,
                l.OverallResult,
                l.Notes,
                l.OrderPlaced,
                l.CreatedAtUtc))
        ];

        BriefingOpportunityDto[] opportunities = await db.SalesOpportunities.AsNoTracking()
            .Where(o => o.WholesalerBusinessId == meeting.WholesalerBusinessId
                        && o.RetailerBusinessId == meeting.RetailerBusinessId
                        && o.Stage != OpportunityStage.ClosedLost)
            .OrderByDescending(o => o.LastActivityAtUtc)
            .Take(10)
            .Select(o => new BriefingOpportunityDto(o.Id, o.Stage, o.LastActivityAtUtc))
            .ToArrayAsync(token);

        Guid[] productIds = [.. meeting.ProductReferences.Select(p => p.ProductId).Distinct()];
        Dictionary<Guid, bool> availability = await catalogue.FindProductAvailabilityAsync(productIds, token);
        MeetingProductRefDto[] productRefs =
        [
            .. meeting.ProductReferences.OrderBy(p => p.Position)
                .Select(p => new MeetingProductRefDto(
                    p.ProductId, p.ProductName, p.ImageId, p.RetailerUnitPrice,
                    availability.GetValueOrDefault(p.ProductId)))
        ];

        bool isNewProspect = purchaseHistory.Length == 0 && teamLogs.Length == 0;
        return Results.Ok(new MeetingBriefingDto(
            meeting.Id,
            wholesalerName,
            meeting.ProposedStartUtc,
            meeting.DurationMinutes,
            meeting.LocationType,
            meeting.Agenda,
            meeting.Status,
            retailer,
            purchaseHistory,
            teamLogs,
            opportunities,
            productRefs,
            isNewProspect,
            meeting.PrivatePrepNotes));
    }

    public async Task<IResult> SavePrivateNotesAsync(
        Guid meetingId, Guid salespersonMemberId, SavePrivateNotesInput input, CancellationToken token)
    {
        string? notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes?.Length > MeetingRequest.PrivateNotesMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["notes"] = [$"Private notes must be at most {MeetingRequest.PrivateNotesMaxLength:N0} characters."]
            });
        }

        MeetingRequest? meeting = await db.MeetingRequests.SingleOrDefaultAsync(m => m.Id == meetingId, token);
        if (meeting is null)
            return Results.NotFound();
        if (meeting.SalespersonMemberId != salespersonMemberId)
            return Results.Forbid();

        meeting.PrivatePrepNotes = notes;
        meeting.UpdatedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(token);
        return Results.NoContent();
    }

    public async Task<IResult> SendOutreachAsync(
        Guid salespersonMemberId, SendProductOutreachInput input, CancellationToken token)
    {
        var errors = new Dictionary<string, string[]>();
        string? note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (input.WholesalerBusinessId == Guid.Empty)
            errors["wholesalerBusinessId"] = ["Choose the wholesaler you represent."];
        if (input.RetailerBusinessId == Guid.Empty)
            errors["retailerBusinessId"] = ["Choose a retailer."];
        if (input.ProductId == Guid.Empty)
            errors["productId"] = ["Choose an active product to share."];
        if (note?.Length > ProductOutreachMessage.NoteMaxLength)
            errors["note"] = [$"Note must be at most {ProductOutreachMessage.NoteMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (!await HasActiveAffiliationAsync(salespersonMemberId, input.WholesalerBusinessId, token))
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
            select new { business.Id, business.Name, business.OwnerMemberId })
            .SingleOrDefaultAsync(token);
        if (retailer is null || retailer.OwnerMemberId == salespersonMemberId)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["retailerBusinessId"] = ["Choose an active retailer business."]
            });
        }

        ReferencedProductInfo[] products = await catalogue.FindWholesalerProductsAsync(
            input.WholesalerBusinessId, [input.ProductId], token);
        if (products.Length != 1)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["productId"] = ["Only active products from the selected wholesaler can be shared."]
            });
        }

        ReferencedProductInfo product = products[0];
        DateTimeOffset now = clock.GetUtcNow();
        var message = new ProductOutreachMessage
        {
            Id = Guid.NewGuid(),
            SalespersonMemberId = salespersonMemberId,
            WholesalerBusinessId = wholesaler.Id,
            RetailerBusinessId = retailer.Id,
            RetailerMemberId = retailer.OwnerMemberId,
            ProductId = product.Id,
            ProductName = Truncate(product.Name, ProductOutreachMessage.ProductNameMaxLength),
            ImageId = product.ImageId,
            RetailerUnitPrice = product.RetailerUnitPrice,
            Note = note,
            SentAtUtc = now
        };
        db.ProductOutreachMessages.Add(message);
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = retailer.OwnerMemberId,
            Kind = AlertKind.ProductProposedToRetailer,
            SubjectId = message.Id,
            Title = Truncate(product.Name, OutgoingAlert.DefaultTitleLimit),
            ActorId = salespersonMemberId,
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(token);
        await alerts.DeliverAsync(token);

        Dictionary<Guid, string> memberNames = await members.FindNamesAsync([salespersonMemberId], token);
        var dto = new ProductOutreachDto(
            message.Id,
            wholesaler.Id,
            wholesaler.Name,
            retailer.Id,
            retailer.Name,
            salespersonMemberId,
            memberNames.GetValueOrDefault(salespersonMemberId) ?? "Salesperson",
            message.ProductId,
            message.ProductName,
            message.ImageId,
            message.RetailerUnitPrice,
            product.IsAvailable,
            message.Note,
            message.SentAtUtc);
        return Results.Created($"/api/v1/meetings/outreach/{message.Id}", dto);
    }

    public async Task<ProductOutreachDto[]> ListOutreachAsync(
        Guid memberId, CommerceRole activeRole, CancellationToken token)
    {
        bool isSalesperson = activeRole == CommerceRole.Salesperson;
        ProductOutreachMessage[] rows = await db.ProductOutreachMessages.AsNoTracking()
            .Where(m => isSalesperson ? m.SalespersonMemberId == memberId : m.RetailerMemberId == memberId)
            .OrderByDescending(m => m.SentAtUtc)
            .ThenByDescending(m => m.Id)
            .Take(50)
            .ToArrayAsync(token);

        if (rows.Length == 0)
            return [];

        Guid[] businessIds = [.. rows.SelectMany(r => new[] { r.WholesalerBusinessId, r.RetailerBusinessId }).Distinct()];
        Dictionary<Guid, string> businessNames = await db.Businesses.AsNoTracking()
            .Where(b => businessIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, token);
        Guid[] salespersonIds = [.. rows.Select(r => r.SalespersonMemberId).Distinct()];
        Dictionary<Guid, string> memberNames = await members.FindNamesAsync(salespersonIds, token);
        Guid[] productIds = [.. rows.Select(r => r.ProductId).Distinct()];
        Dictionary<Guid, bool> availability = await catalogue.FindProductAvailabilityAsync(productIds, token);

        return
        [
            .. rows.Select(r => new ProductOutreachDto(
                r.Id,
                r.WholesalerBusinessId,
                businessNames.GetValueOrDefault(r.WholesalerBusinessId) ?? "Wholesaler",
                r.RetailerBusinessId,
                businessNames.GetValueOrDefault(r.RetailerBusinessId) ?? "Retailer",
                r.SalespersonMemberId,
                memberNames.GetValueOrDefault(r.SalespersonMemberId) ?? "Former member",
                r.ProductId,
                r.ProductName,
                r.ImageId,
                r.RetailerUnitPrice,
                availability.GetValueOrDefault(r.ProductId),
                r.Note,
                r.SentAtUtc))
        ];
    }

    private static string FirstNameOf(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return "Colleague";
        string trimmed = fullName.Trim();
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    internal async Task<MeetingConflictDto[]> FindConfirmedConflictsAsync(
        Guid salespersonMemberId, DateTimeOffset start, int durationMinutes, Guid? excludeId, CancellationToken token)
    {
        DateTimeOffset end = start.AddMinutes(durationMinutes);
        var candidates = await db.MeetingRequests.AsNoTracking()
            .Where(m => m.SalespersonMemberId == salespersonMemberId
                        && m.Status == MeetingStatus.Confirmed
                        && (excludeId == null || m.Id != excludeId)
                        && m.ProposedStartUtc < end)
            .Select(m => new { m.Id, m.WholesalerBusinessId, m.RetailerBusinessId, m.ProposedStartUtc, m.DurationMinutes })
            .ToArrayAsync(token);

        var overlapping = candidates
            .Where(c => c.ProposedStartUtc.AddMinutes(c.DurationMinutes) > start)
            .ToArray();
        if (overlapping.Length == 0)
            return [];

        Guid[] businessIds = [.. overlapping.SelectMany(o => new[] { o.WholesalerBusinessId, o.RetailerBusinessId }).Distinct()];
        Dictionary<Guid, string> names = await db.Businesses.AsNoTracking()
            .Where(b => businessIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, token);

        return
        [
            .. overlapping.Select(o => new MeetingConflictDto(
                o.Id,
                names.GetValueOrDefault(o.WholesalerBusinessId) ?? "Wholesaler",
                names.GetValueOrDefault(o.RetailerBusinessId) ?? "Retailer",
                o.ProposedStartUtc,
                o.DurationMinutes))
        ];
    }

    private Task<bool> HasActiveAffiliationAsync(Guid salespersonMemberId, Guid wholesalerBusinessId, CancellationToken token) =>
        db.Affiliations.AsNoTracking().AnyAsync(
            a => a.SalespersonMemberId == salespersonMemberId
                 && a.BusinessId == wholesalerBusinessId
                 && a.Status == AffiliationStatus.Accepted,
            token);

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];

    private static string EscapeLike(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);
}
