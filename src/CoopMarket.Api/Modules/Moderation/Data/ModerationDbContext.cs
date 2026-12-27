using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Moderation.Data;

internal sealed class ModerationDbContext(DbContextOptions<ModerationDbContext> options) : DbContext(options)
{
    public const string Schema = "moderation";

    /// <summary>Rejects changes and deletions. The migration creates it.</summary>
    public const string PermanentTrigger = "TR_ConversationAccesses_Permanent";

    private const int AccountIdMaxLength = 450;

    // OpenID Connect IDs are case-sensitive, and SQL Server usually isn't.
    private const string AccountIdCollation = "Latin1_General_100_BIN2";

    public DbSet<ModerationCase> Cases => Set<ModerationCase>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<ConversationAccess> ConversationAccesses => Set<ConversationAccess>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutgoingAlerts();

        modelBuilder.Entity<ModerationCase>(moderated =>
        {
            moderated.Property(x => x.Id).ValueGeneratedNever();
            moderated.Property(x => x.Title).HasMaxLength(Listing.TitleMaxLength);
            moderated.Property(x => x.Description).HasMaxLength(Listing.DescriptionMaxLength);
            moderated.Property(x => x.Note).HasMaxLength(ModerationCase.NoteMaxLength);
            moderated.Property(x => x.Version).IsRowVersion();
            // One open case for the same thing at a time.
            moderated.HasIndex(x => new { x.SubjectType, x.SubjectId, x.MemberId }).IsUnique().HasFilter("[Outcome] IS NULL");
            moderated.HasIndex(x => new { x.Severity, x.OpenedAtUtc, x.Id }, "IX_Cases_OpenQueue")
                .IsDescending(true, false, false)
                .HasFilter("[Outcome] IS NULL");
            moderated.HasIndex(x => new { x.ClosedAtUtc, x.Id }, "IX_Cases_ClosedAtUtc")
                .IsDescending(true, false)
                .IncludeProperties(x => x.Outcome);
            moderated.HasIndex(x => x.MemberId);
            moderated.Property(x => x.ReviewNote).HasMaxLength(ModerationCase.NoteMaxLength);
            moderated.HasIndex(x => x.ClosedAtUtc, "IX_Cases_Escalated")
                .HasFilter($"[Outcome] = {(int)CaseOutcome.Escalated} AND [Review] IS NULL");
            moderated.HasIndex(x => x.MustRemoveListing).HasFilter("[MustRemoveListing] = 1");
            moderated.HasMany(x => x.Reports).WithOne().HasForeignKey(x => x.CaseId);
            moderated.HasMany(x => x.Events).WithOne().HasForeignKey(x => x.CaseId);
        });

        modelBuilder.Entity<Report>(report =>
        {
            report.Property(x => x.Id).ValueGeneratedNever();
            report.Property(x => x.Details).HasMaxLength(Report.DetailsMaxLength);
            report.HasIndex(x => new { x.ReporterId, x.ReportedAtUtc });
        });

        modelBuilder.Entity<CaseEvent>(step =>
        {
            step.ToTable("CaseEvents");
            step.Property(x => x.AccountId).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            step.Property(x => x.Detail).HasMaxLength(50);
        });

        modelBuilder.Entity<ConversationAccess>(access =>
        {
            access.ToTable(table => table.HasTrigger(PermanentTrigger));
            access.Property(x => x.AccountId).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            access.HasIndex(x => x.ConversationId);
        });
    }
}
