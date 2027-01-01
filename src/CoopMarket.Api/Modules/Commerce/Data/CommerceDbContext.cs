using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce.Data;

internal sealed class CommerceDbContext(DbContextOptions<CommerceDbContext> options) : DbContext(options)
{
    public const string Schema = "commerce";

    public DbSet<MemberRole> MemberRoles => Set<MemberRole>();
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<BusinessChange> BusinessChanges => Set<BusinessChange>();
    public DbSet<Affiliation> Affiliations => Set<Affiliation>();
    public DbSet<MeetingRequest> MeetingRequests => Set<MeetingRequest>();
    public DbSet<MeetingProductReference> MeetingProductReferences => Set<MeetingProductReference>();
    public DbSet<SalespersonCalendarEntry> SalespersonCalendarEntries => Set<SalespersonCalendarEntry>();
    public DbSet<PostMeetingLog> PostMeetingLogs => Set<PostMeetingLog>();
    public DbSet<PostMeetingLogEdit> PostMeetingLogEdits => Set<PostMeetingLogEdit>();
    public DbSet<SalesOpportunity> SalesOpportunities => Set<SalesOpportunity>();
    public DbSet<SalesOpportunityTransition> SalesOpportunityTransitions => Set<SalesOpportunityTransition>();
    public DbSet<ProductOutreachMessage> ProductOutreachMessages => Set<ProductOutreachMessage>();
    public DbSet<SalesCoachingNote> SalesCoachingNotes => Set<SalesCoachingNote>();
    public DbSet<SalesTerritory> SalesTerritories => Set<SalesTerritory>();
    public DbSet<SalesTerritoryCounty> SalesTerritoryCounties => Set<SalesTerritoryCounty>();
    public DbSet<SalesTerritoryAssignment> SalesTerritoryAssignments => Set<SalesTerritoryAssignment>();
    public DbSet<SalesTerritoryAssignmentAudit> SalesTerritoryAssignmentAudits => Set<SalesTerritoryAssignmentAudit>();
    public DbSet<TradeLocation> TradeLocations => Set<TradeLocation>();
    public DbSet<SalespersonLocationAssignment> SalespersonLocationAssignments => Set<SalespersonLocationAssignment>();
    public DbSet<LocationVisit> LocationVisits => Set<LocationVisit>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<MemberRole>(role =>
        {
            role.ToTable(table => table.HasCheckConstraint("CK_MemberRoles_ValidRole", "[Role] IN (1, 2, 3, 4)"));
            role.HasKey(x => new { x.MemberId, x.Role });
            // A member has one starting role at a time.
            role.HasIndex(x => x.MemberId).IsUnique().HasFilter("[IsDefault] = 1")
                .HasDatabaseName("IX_MemberRoles_OneDefault");
        });

        modelBuilder.Entity<Business>(business =>
        {
            business.ToTable(table => table.HasCheckConstraint(
                "CK_Businesses_VatOrNotRegistered", "([IsNotVatRegistered] = 0 OR [VatNumber] IS NULL)"));
            business.Property(x => x.Id).ValueGeneratedNever();
            business.HasIndex(x => new { x.Name, x.Id }).HasFilter("[IsComplete] = 1 AND [IsHidden] = 0")
                .IncludeProperties(x => new { x.OwnerMemberId, x.Place });
            business.HasIndex(x => x.OwnerMemberId).IsUnique();
            business.HasIndex(x => new { x.IsComplete, x.IsHidden }).HasFilter("[IsComplete] = 1 AND [IsHidden] = 0");
            business.Property(x => x.Name).HasMaxLength(Business.NameMaxLength);
            business.Property(x => x.ContactEmail).HasMaxLength(Business.ContactEmailMaxLength);
            business.Property(x => x.VatNumber).HasMaxLength(Business.VatNumberMaxLength);
            business.Property(x => x.AddressLine1).HasMaxLength(Business.AddressLineMaxLength);
            business.Property(x => x.AddressLine2).HasMaxLength(Business.AddressLineMaxLength);
            business.Property(x => x.Place).HasMaxLength(Area.NameMaxLength);
            business.Property(x => x.Phone).HasMaxLength(Business.PhoneMaxLength);
            business.Property(x => x.Postcode).HasMaxLength(Business.PostcodeMaxLength);
            business.Property(x => x.Version).IsRowVersion();
        });

        modelBuilder.Entity<BusinessChange>(change =>
        {
            change.Property(x => x.Id).ValueGeneratedNever();
            change.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);
            change.HasIndex(x => new { x.BusinessId, x.ChangedAtUtc });
            change.HasIndex(x => x.ChangedByMemberId);
            change.Property(x => x.ChangedFields).HasMaxLength(BusinessChange.ChangedFieldsMaxLength);
            change.Property(x => x.Name).HasMaxLength(Business.NameMaxLength);
            change.Property(x => x.ContactEmail).HasMaxLength(Business.ContactEmailMaxLength);
            change.Property(x => x.VatNumber).HasMaxLength(Business.VatNumberMaxLength);
            change.Property(x => x.AddressLine1).HasMaxLength(Business.AddressLineMaxLength);
            change.Property(x => x.AddressLine2).HasMaxLength(Business.AddressLineMaxLength);
            change.Property(x => x.Place).HasMaxLength(Area.NameMaxLength);
            change.Property(x => x.Phone).HasMaxLength(Business.PhoneMaxLength);
            change.Property(x => x.Postcode).HasMaxLength(Business.PostcodeMaxLength);
        });

        modelBuilder.Entity<Affiliation>(affiliation =>
        {
            affiliation.ToTable(table =>
            {
                table.HasCheckConstraint("CK_Affiliations_ValidStatus", "[Status] IN (1, 2, 3, 4)");
                table.HasCheckConstraint("CK_Affiliations_NotSelf", "[WholesalerMemberId] <> [SalespersonMemberId]");
            });
            affiliation.Property(x => x.Id).ValueGeneratedNever();
            affiliation.HasOne<Business>().WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Restrict);
            // At most one waiting request or active affiliation per salesperson and wholesaler.
            affiliation.HasIndex(x => new { x.BusinessId, x.SalespersonMemberId })
                .IsUnique()
                .HasFilter("[Status] IN (1, 2)")
                .HasDatabaseName("IX_Affiliations_OnePendingOrActive");
            affiliation.HasIndex(x => new { x.WholesalerMemberId, x.Status, x.RequestedAtUtc });
            affiliation.HasIndex(x => new { x.SalespersonMemberId, x.Status, x.RequestedAtUtc });
            affiliation.Property(x => x.Note).HasMaxLength(Affiliation.NoteMaxLength);
            affiliation.Property(x => x.Version).IsRowVersion();
        });

        modelBuilder.Entity<MeetingRequest>(meeting =>
        {
            meeting.ToTable(table =>
            {
                table.HasCheckConstraint("CK_MeetingRequests_ValidStatus", "[Status] IN (1, 2, 3, 4, 5, 6, 7, 8)");
                table.HasCheckConstraint("CK_MeetingRequests_ValidLocation", "[LocationType] IN (1, 2)");
                table.HasCheckConstraint("CK_MeetingRequests_ValidDuration", "[DurationMinutes] BETWEEN 15 AND 240");
                table.HasCheckConstraint("CK_MeetingRequests_NotSelf", "[SalespersonMemberId] <> [RetailerMemberId]");
            });
            meeting.Property(x => x.Id).ValueGeneratedNever();
            meeting.Property(x => x.Agenda).HasMaxLength(MeetingRequest.AgendaMaxLength);
            meeting.Property(x => x.CancelReason).HasMaxLength(MeetingRequest.ReasonMaxLength);
            meeting.Property(x => x.DeclineReason).HasMaxLength(MeetingRequest.ReasonMaxLength);
            meeting.Property(x => x.PrivatePrepNotes).HasMaxLength(MeetingRequest.PrivateNotesMaxLength);
            meeting.Property(x => x.Version).IsRowVersion();
            meeting.HasIndex(x => new { x.SalespersonMemberId, x.Status, x.ProposedStartUtc });
            meeting.HasIndex(x => new { x.RetailerMemberId, x.Status, x.ProposedStartUtc });
            meeting.HasIndex(x => new { x.Status, x.CreatedAtUtc }).HasFilter("[Status] = 1");
            meeting.HasMany(x => x.ProductReferences).WithOne().HasForeignKey(x => x.MeetingRequestId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MeetingProductReference>(reference =>
        {
            reference.HasKey(x => new { x.MeetingRequestId, x.ProductId });
            reference.Property(x => x.ProductName).HasMaxLength(MeetingProductReference.NameMaxLength);
            reference.Property(x => x.RetailerUnitPrice).HasPrecision(12, 2);
        });

        modelBuilder.Entity<SalespersonCalendarEntry>(entry =>
        {
            entry.ToTable(table =>
            {
                table.HasCheckConstraint("CK_SalespersonCalendarEntries_ValidKind", "[Kind] IN (1, 2)");
                table.HasCheckConstraint("CK_SalespersonCalendarEntries_ValidDuration", "[DurationMinutes] BETWEEN 15 AND 720");
            });
            entry.Property(x => x.Id).ValueGeneratedNever();
            entry.Property(x => x.Title).HasMaxLength(SalespersonCalendarEntry.TitleMaxLength);
            entry.Property(x => x.Notes).HasMaxLength(SalespersonCalendarEntry.NotesMaxLength);
            entry.Property(x => x.Region).HasMaxLength(SalespersonCalendarEntry.RegionMaxLength);
            entry.HasIndex(x => new { x.SalespersonMemberId, x.StartUtc });
        });

        modelBuilder.Entity<PostMeetingLog>(log =>
        {
            log.ToTable(table =>
            {
                table.HasCheckConstraint("CK_PostMeetingLogs_ValidAttendance", "[AttendanceOutcome] IN (1, 2, 3)");
                table.HasCheckConstraint("CK_PostMeetingLogs_ValidResult", "[OverallResult] IN (1, 2, 3)");
            });
            log.Property(x => x.Id).ValueGeneratedNever();
            log.Property(x => x.Notes).HasMaxLength(PostMeetingLog.NotesMaxLength);
            log.Property(x => x.ProductsDiscussedJson).HasMaxLength(PostMeetingLog.ProductsJsonMaxLength);
            log.HasIndex(x => x.MeetingRequestId).IsUnique();
            log.HasIndex(x => new { x.WholesalerBusinessId, x.RetailerBusinessId, x.CreatedAtUtc });
            log.HasOne<MeetingRequest>().WithOne().HasForeignKey<PostMeetingLog>(x => x.MeetingRequestId).OnDelete(DeleteBehavior.Cascade);
            log.HasMany(x => x.Edits).WithOne().HasForeignKey(x => x.PostMeetingLogId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PostMeetingLogEdit>(edit =>
        {
            edit.Property(x => x.Id).ValueGeneratedNever();
            edit.Property(x => x.ChangedFields).HasMaxLength(PostMeetingLogEdit.ChangedFieldsMaxLength);
            edit.Property(x => x.PreviousNotes).HasMaxLength(PostMeetingLog.NotesMaxLength);
            edit.HasIndex(x => new { x.PostMeetingLogId, x.EditedAtUtc });
        });

        modelBuilder.Entity<SalesOpportunity>(opp =>
        {
            opp.ToTable(table => table.HasCheckConstraint("CK_SalesOpportunities_ValidStage", "[Stage] IN (1, 2, 3, 4, 5, 6, 7)"));
            opp.Property(x => x.Id).ValueGeneratedNever();
            opp.Property(x => x.ClosedLostReason).HasMaxLength(SalesOpportunity.ReasonMaxLength);
            opp.HasIndex(x => new { x.SalespersonMemberId, x.WholesalerBusinessId, x.RetailerBusinessId }).IsUnique();
            opp.HasIndex(x => new { x.WholesalerBusinessId, x.RetailerBusinessId });
            opp.HasMany(x => x.Transitions).WithOne().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SalesOpportunityTransition>(transition =>
        {
            transition.ToTable(table =>
            {
                table.HasCheckConstraint("CK_SalesOpportunityTransitions_ValidToStage", "[ToStage] IN (1, 2, 3, 4, 5, 6, 7)");
                table.HasCheckConstraint("CK_SalesOpportunityTransitions_ValidFromStage", "[FromStage] IS NULL OR [FromStage] IN (1, 2, 3, 4, 5, 6, 7)");
            });
            transition.Property(x => x.Id).ValueGeneratedNever();
            transition.Property(x => x.Reason).HasMaxLength(SalesOpportunity.ReasonMaxLength);
            transition.HasIndex(x => new { x.OpportunityId, x.ChangedAtUtc });
        });

        modelBuilder.Entity<ProductOutreachMessage>(message =>
        {
            message.ToTable(table => table.HasCheckConstraint(
                "CK_ProductOutreachMessages_NotSelf", "[SalespersonMemberId] <> [RetailerMemberId]"));
            message.Property(x => x.Id).ValueGeneratedNever();
            message.Property(x => x.ProductName).HasMaxLength(ProductOutreachMessage.ProductNameMaxLength);
            message.Property(x => x.RetailerUnitPrice).HasPrecision(12, 2);
            message.Property(x => x.Note).HasMaxLength(ProductOutreachMessage.NoteMaxLength);
            message.HasIndex(x => new { x.SalespersonMemberId, x.SentAtUtc });
            message.HasIndex(x => new { x.RetailerMemberId, x.SentAtUtc });
            message.HasIndex(x => new { x.WholesalerBusinessId, x.SentAtUtc });
        });

        modelBuilder.Entity<SalesCoachingNote>(note =>
        {
            note.Property(x => x.Id).ValueGeneratedNever();
            note.Property(x => x.Note).HasMaxLength(SalesCoachingNote.NoteMaxLength);
            note.HasIndex(x => new { x.WholesalerBusinessId, x.SalespersonMemberId, x.CreatedAtUtc });
            note.HasIndex(x => x.AuthorMemberId);
        });

        modelBuilder.Entity<SalesTerritory>(territory =>
        {
            territory.Property(x => x.Id).ValueGeneratedNever();
            territory.Property(x => x.Name).HasMaxLength(SalesTerritory.NameMaxLength);
            territory.Property(x => x.NormalizedName).HasMaxLength(SalesTerritory.NameMaxLength);
            territory.Property(x => x.Description).HasMaxLength(SalesTerritory.DescriptionMaxLength);
            territory.HasIndex(x => new { x.WholesalerBusinessId, x.NormalizedName })
                .IsUnique()
                .HasDatabaseName("IX_SalesTerritories_UniqueNamePerWholesaler");
            territory.HasMany(x => x.Counties)
                .WithOne()
                .HasForeignKey(x => x.TerritoryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SalesTerritoryCounty>(county =>
        {
            county.HasKey(x => new { x.TerritoryId, x.County });
            county.Property(x => x.County).HasMaxLength(SalesTerritory.CountyMaxLength);
        });

        modelBuilder.Entity<SalesTerritoryAssignment>(assignment =>
        {
            assignment.HasKey(x => new { x.TerritoryId, x.SalespersonMemberId });
            assignment.HasOne<SalesTerritory>()
                .WithMany()
                .HasForeignKey(x => x.TerritoryId)
                .OnDelete(DeleteBehavior.Cascade);
            assignment.HasIndex(x => new { x.SalespersonMemberId, x.WholesalerBusinessId });
            assignment.HasIndex(x => new { x.WholesalerBusinessId, x.TerritoryId });
        });

        modelBuilder.Entity<SalesTerritoryAssignmentAudit>(audit =>
        {
            audit.ToTable(table => table.HasCheckConstraint("CK_SalesTerritoryAssignmentAudits_ValidAction", "[Action] IN (1, 2)"));
            audit.Property(x => x.Id).ValueGeneratedNever();
            audit.HasOne<SalesTerritory>()
                .WithMany()
                .HasForeignKey(x => x.TerritoryId)
                .OnDelete(DeleteBehavior.Cascade);
            audit.HasIndex(x => new { x.WholesalerBusinessId, x.OccurredAtUtc });
        });

        modelBuilder.Entity<TradeLocation>(location =>
        {
            location.Property(x => x.Id).ValueGeneratedNever();
            location.Property(x => x.Name).HasMaxLength(TradeLocation.NameMaxLength);
            location.Property(x => x.AddressLine1).HasMaxLength(TradeLocation.AddressLineMaxLength);
            location.Property(x => x.AddressLine2).HasMaxLength(TradeLocation.AddressLineMaxLength);
            location.Property(x => x.Town).HasMaxLength(TradeLocation.TownMaxLength);
            location.Property(x => x.County).HasMaxLength(TradeLocation.CountyMaxLength);
            location.Property(x => x.Postcode).HasMaxLength(TradeLocation.PostcodeMaxLength);
            location.Property(x => x.ContactName).HasMaxLength(TradeLocation.ContactNameMaxLength);
            location.Property(x => x.ContactPhone).HasMaxLength(TradeLocation.ContactPhoneMaxLength);
            location.HasIndex(x => new { x.WholesalerBusinessId, x.IsActive, x.Name });
            location.HasIndex(x => new { x.PrimarySalespersonMemberId, x.WholesalerBusinessId });
        });

        modelBuilder.Entity<SalespersonLocationAssignment>(assignment =>
        {
            assignment.HasKey(x => new { x.LocationId, x.SalespersonMemberId });
            assignment.HasOne<TradeLocation>()
                .WithMany()
                .HasForeignKey(x => x.LocationId)
                .OnDelete(DeleteBehavior.Cascade);
            assignment.HasIndex(x => new { x.SalespersonMemberId, x.WholesalerBusinessId });
            assignment.HasIndex(x => new { x.WholesalerBusinessId, x.LocationId });
        });

        modelBuilder.Entity<LocationVisit>(visit =>
        {
            visit.ToTable(table => table.HasCheckConstraint("CK_LocationVisits_ValidOutcome", "[Outcome] IN (1, 2, 3)"));
            visit.Property(x => x.Id).ValueGeneratedNever();
            visit.Property(x => x.Notes).HasMaxLength(LocationVisit.NotesMaxLength);
            visit.HasOne<TradeLocation>()
                .WithMany()
                .HasForeignKey(x => x.LocationId)
                .OnDelete(DeleteBehavior.Cascade);
            visit.HasIndex(x => new { x.LocationId, x.VisitedAtUtc });
            visit.HasIndex(x => new { x.WholesalerBusinessId, x.IsOutOfTerritory, x.VisitedAtUtc });
        });

        modelBuilder.AddOutgoingAlerts();
    }
}
