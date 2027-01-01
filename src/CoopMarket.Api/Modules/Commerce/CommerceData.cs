using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members.DataExport;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce;

internal sealed class CommerceData(CommerceDbContext db) : IMemberDataSource
{
    public async Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        List<MemberRole> roles = await db.MemberRoles.AsNoTracking()
            .Where(role => role.MemberId == member.Id)
            .OrderBy(role => role.Role)
            .ToListAsync(cancellationToken);
        Business? business = await db.Businesses.AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.OwnerMemberId == member.Id, cancellationToken);
        List<BusinessChange> changes = business is null
            ? []
            : await db.BusinessChanges.AsNoTracking()
                .Where(change => change.BusinessId == business.Id)
                .OrderBy(change => change.ChangedAtUtc)
                .ToListAsync(cancellationToken);
        List<Affiliation> affiliations = await db.Affiliations.AsNoTracking()
            .Where(affiliation => affiliation.WholesalerMemberId == member.Id || affiliation.SalespersonMemberId == member.Id)
            .OrderBy(affiliation => affiliation.RequestedAtUtc)
            .ThenBy(affiliation => affiliation.Id)
            .ToListAsync(cancellationToken);
        List<MeetingRequest> meetings = await db.MeetingRequests.AsNoTracking()
            .Include(m => m.ProductReferences)
            .Where(m => m.SalespersonMemberId == member.Id || m.RetailerMemberId == member.Id)
            .OrderBy(m => m.CreatedAtUtc)
            .ThenBy(m => m.Id)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        List<SalespersonCalendarEntry> calendarEntries = await db.SalespersonCalendarEntries.AsNoTracking()
            .Where(entry => entry.SalespersonMemberId == member.Id)
            .OrderBy(entry => entry.StartUtc)
            .ThenBy(entry => entry.Id)
            .ToListAsync(cancellationToken);
        List<PostMeetingLog> postMeetingLogs = await db.PostMeetingLogs.AsNoTracking()
            .Include(l => l.Edits)
            .Where(l => l.SalespersonMemberId == member.Id)
            .OrderBy(l => l.CreatedAtUtc)
            .ThenBy(l => l.Id)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        List<SalesOpportunity> opportunities = await db.SalesOpportunities.AsNoTracking()
            .Include(o => o.Transitions)
            .Where(o => o.SalespersonMemberId == member.Id)
            .OrderBy(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        List<ProductOutreachMessage> outreachMessages = await db.ProductOutreachMessages.AsNoTracking()
            .Where(m => m.SalespersonMemberId == member.Id || m.RetailerMemberId == member.Id)
            .OrderBy(m => m.SentAtUtc)
            .ThenBy(m => m.Id)
            .ToListAsync(cancellationToken);
        // Coaching notes are strictly private to the Wholesaler Admin who wrote them.
        List<SalesCoachingNote> coachingNotes = await db.SalesCoachingNotes.AsNoTracking()
            .Where(n => n.AuthorMemberId == member.Id)
            .OrderBy(n => n.CreatedAtUtc)
            .ThenBy(n => n.Id)
            .ToListAsync(cancellationToken);
        List<SalesTerritory> territories = business is null
            ? []
            : await db.SalesTerritories.AsNoTracking()
                .Include(t => t.Counties)
                .Where(t => t.WholesalerBusinessId == business.Id)
                .OrderBy(t => t.Name)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);
        var myAssignments = await (
            from assignment in db.SalesTerritoryAssignments.AsNoTracking()
            join territory in db.SalesTerritories.AsNoTracking() on assignment.TerritoryId equals territory.Id
            join wholesaler in db.Businesses.AsNoTracking() on assignment.WholesalerBusinessId equals wholesaler.Id
            where assignment.SalespersonMemberId == member.Id
            orderby wholesaler.Name, territory.Name
            select new
            {
                TerritoryName = territory.Name,
                WholesalerName = wholesaler.Name,
                assignment.AssignedAtUtc
            })
            .ToArrayAsync(cancellationToken);
        List<TradeLocation> tradeLocations = business is null
            ? []
            : await db.TradeLocations.AsNoTracking()
                .Where(location => location.WholesalerBusinessId == business.Id)
                .OrderBy(location => location.Name)
                .ToListAsync(cancellationToken);
        var locationAssignments = await (
            from assignment in db.SalespersonLocationAssignments.AsNoTracking()
            join location in db.TradeLocations.AsNoTracking() on assignment.LocationId equals location.Id
            join wholesaler in db.Businesses.AsNoTracking() on assignment.WholesalerBusinessId equals wholesaler.Id
            where assignment.SalespersonMemberId == member.Id
            orderby wholesaler.Name, location.Name
            select new
            {
                LocationName = location.Name,
                location.County,
                WholesalerName = wholesaler.Name,
                assignment.IsOutOfTerritory,
                assignment.AssignedAtUtc
            })
            .ToArrayAsync(cancellationToken);
        var locationVisits = await (
            from visit in db.LocationVisits.AsNoTracking()
            join location in db.TradeLocations.AsNoTracking() on visit.LocationId equals location.Id
            where visit.SalespersonMemberId == member.Id
            orderby visit.VisitedAtUtc
            select new
            {
                LocationName = location.Name,
                location.County,
                visit.VisitedAtUtc,
                visit.Outcome,
                visit.Notes,
                visit.IsOutOfTerritory
            })
            .ToArrayAsync(cancellationToken);
        Guid[] businessIds =
        [
            .. affiliations.Select(affiliation => affiliation.BusinessId)
                .Concat(meetings.SelectMany(m => new[] { m.WholesalerBusinessId, m.RetailerBusinessId }))
                .Concat(outreachMessages.SelectMany(m => new[] { m.WholesalerBusinessId, m.RetailerBusinessId }))
                .Distinct()
        ];
        Dictionary<Guid, string> businessNames = businessIds.Length == 0
            ? []
            : await db.Businesses.AsNoTracking()
                .Where(profile => businessIds.Contains(profile.Id))
                .ToDictionaryAsync(profile => profile.Id, profile => profile.Name, cancellationToken);
        Guid[] otherMemberIds =
        [
            .. affiliations.Select(affiliation =>
                    affiliation.WholesalerMemberId == member.Id ? affiliation.SalespersonMemberId : affiliation.WholesalerMemberId)
                .Concat(meetings.Select(m =>
                    m.SalespersonMemberId == member.Id ? m.RetailerMemberId : m.SalespersonMemberId))
                .Concat(outreachMessages.Select(m =>
                    m.SalespersonMemberId == member.Id ? m.RetailerMemberId : m.SalespersonMemberId))
        ];

        return new PendingExportSections(otherMemberIds, names =>
        [
            new ExportSection("marketplaceRoles", "Your marketplace roles", roles.Select(role => new
            {
                role.Role,
                role.IsDefault,
                AddedAt = role.AddedAtUtc
            }).ToArray()),
            new ExportSection("businessProfile", "Your business profile", business is null
                ? []
                : new object[]
                {
                    new
                    {
                        business.Name,
                        business.ContactEmail,
                        NotRegisteredForVat = business.IsNotVatRegistered,
                        business.VatNumber,
                        business.AddressLine1,
                        business.AddressLine2,
                        TownOrVillage = business.Place,
                        business.Postcode,
                        business.Phone,
                        Complete = business.IsComplete,
                        CreatedAt = business.CreatedAtUtc,
                        UpdatedAt = business.UpdatedAtUtc
                    }
                }),
            new ExportSection("businessProfileChanges", "Changes to your business profile", changes.Select(change => new
            {
                ChangedAt = change.ChangedAtUtc,
                change.ChangedFields,
                change.Name,
                change.ContactEmail,
                NotRegisteredForVat = change.IsNotVatRegistered,
                change.VatNumber,
                change.AddressLine1,
                change.AddressLine2,
                TownOrVillage = change.Place,
                change.Postcode,
                change.Phone,
                Complete = change.IsComplete
            }).ToArray()),
            new ExportSection("affiliations", "Your affiliations", affiliations.Select(affiliation =>
            {
                bool isWholesaler = affiliation.WholesalerMemberId == member.Id;
                Guid otherId = isWholesaler ? affiliation.SalespersonMemberId : affiliation.WholesalerMemberId;
                return new
                {
                    Role = isWholesaler ? "Wholesaler" : "Salesperson",
                    BusinessName = businessNames.GetValueOrDefault(affiliation.BusinessId) ?? "",
                    OtherMember = names[otherId],
                    affiliation.Status,
                    affiliation.Note,
                    RequestedAt = affiliation.RequestedAtUtc,
                    DecidedAt = affiliation.DecidedAtUtc,
                    EndedAt = affiliation.EndedAtUtc
                };
            }).ToArray()),
            new ExportSection("meetingRequests", "Your meeting requests", meetings.Select(meeting =>
            {
                bool isSalesperson = meeting.SalespersonMemberId == member.Id;
                Guid otherId = isSalesperson ? meeting.RetailerMemberId : meeting.SalespersonMemberId;
                return new
                {
                    Role = isSalesperson ? "Salesperson" : "Retailer",
                    Wholesaler = businessNames.GetValueOrDefault(meeting.WholesalerBusinessId) ?? "",
                    Retailer = businessNames.GetValueOrDefault(meeting.RetailerBusinessId) ?? "",
                    OtherMember = names[otherId],
                    meeting.ProposedStartUtc,
                    meeting.DurationMinutes,
                    meeting.LocationType,
                    meeting.Agenda,
                    meeting.Status,
                    meeting.RescheduleRoundCount,
                    meeting.CancelReason,
                    meeting.DeclineReason,
                    PrivatePrepNotes = isSalesperson ? meeting.PrivatePrepNotes : null,
                    meeting.CreatedAtUtc,
                    Products = meeting.ProductReferences.OrderBy(p => p.Position)
                        .Select(p => new { p.ProductName, p.RetailerUnitPrice }).ToArray()
                };
            }).ToArray()),
            new ExportSection("salespersonCalendar", "Your calendar entries", calendarEntries.Select(entry => new
            {
                entry.Kind,
                entry.Title,
                entry.Notes,
                entry.StartUtc,
                entry.DurationMinutes,
                entry.Region,
                entry.IsCompleted,
                entry.CreatedAtUtc
            }).ToArray()),
            new ExportSection("postMeetingLogs", "Your post-meeting logs", postMeetingLogs.Select(log => new
            {
                log.AttendanceOutcome,
                log.OverallResult,
                log.Notes,
                log.OrderPlaced,
                log.CreatedAtUtc,
                log.UpdatedAtUtc,
                log.ReadOnlyAfterUtc,
                Edits = log.Edits.OrderBy(e => e.EditedAtUtc)
                    .Select(e => new { e.EditedAtUtc, e.ChangedFields }).ToArray()
            }).ToArray()),
            new ExportSection("salesOpportunities", "Your sales opportunities", opportunities.Select(opp => new
            {
                opp.Stage,
                opp.ClosedLostReason,
                opp.LastActivityAtUtc,
                opp.CreatedAtUtc,
                opp.UpdatedAtUtc,
                Transitions = opp.Transitions.OrderBy(t => t.ChangedAtUtc)
                    .Select(t => new { t.FromStage, t.ToStage, t.Reason, t.IsAutomatic, t.ChangedAtUtc }).ToArray()
            }).ToArray()),
            new ExportSection("productOutreach", "Your product outreach messages", outreachMessages.Select(message =>
            {
                bool isSalesperson = message.SalespersonMemberId == member.Id;
                Guid otherId = isSalesperson ? message.RetailerMemberId : message.SalespersonMemberId;
                return new
                {
                    Role = isSalesperson ? "Salesperson" : "Retailer",
                    Wholesaler = businessNames.GetValueOrDefault(message.WholesalerBusinessId) ?? "",
                    Retailer = businessNames.GetValueOrDefault(message.RetailerBusinessId) ?? "",
                    OtherMember = names[otherId],
                    message.ProductName,
                    message.RetailerUnitPrice,
                    message.Note,
                    message.SentAtUtc
                };
            }).ToArray()),
            new ExportSection("salesCoachingNotes", "Your private sales coaching notes", coachingNotes.Select(note => new
            {
                note.Note,
                note.CreatedAtUtc
            }).ToArray()),
            new ExportSection("salesTerritories", "Your sales territories", territories.Select(t => new
            {
                t.Name,
                t.Description,
                Counties = t.Counties.Select(c => c.County).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray(),
                t.IsActive,
                t.CreatedAtUtc,
                t.DeactivatedAtUtc
            }).ToArray()),
            new ExportSection("salesTerritoryAssignments", "Your territory assignments", myAssignments.Select(a => new
            {
                a.TerritoryName,
                a.WholesalerName,
                a.AssignedAtUtc
            }).ToArray()),
            new ExportSection("tradeLocations", "Your trade locations", tradeLocations.Select(location => new
            {
                location.Name,
                location.AddressLine1,
                location.AddressLine2,
                location.Town,
                location.County,
                location.Postcode,
                location.ContactName,
                location.ContactPhone,
                location.IsActive,
                location.LastVisitedAtUtc,
                location.CreatedAtUtc
            }).ToArray()),
            new ExportSection("locationAssignments", "Your self-assigned locations", locationAssignments.Select(a => new
            {
                a.LocationName,
                a.County,
                a.WholesalerName,
                a.IsOutOfTerritory,
                a.AssignedAtUtc
            }).ToArray()),
            new ExportSection("locationVisits", "Your location visits", locationVisits.Select(v => new
            {
                v.LocationName,
                v.County,
                v.VisitedAtUtc,
                v.Outcome,
                v.Notes,
                v.IsOutOfTerritory
            }).ToArray())
        ]);
    }
}
