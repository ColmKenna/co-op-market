using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts.Data;

internal sealed class AlertsDbContext(DbContextOptions<AlertsDbContext> options) : DbContext(options)
{
    public const string Schema = "alerts";

    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<AlertEmailPreference> EmailPreferences => Set<AlertEmailPreference>();
    public DbSet<QueuedAlertEmail> EmailQueue => Set<QueuedAlertEmail>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Alert>(alert =>
        {
            alert.Property(x => x.Id).ValueGeneratedNever();
            alert.Property(x => x.Title).HasMaxLength(Alert.TitleMaxLength);
            alert.HasIndex(x => new { x.MemberId, x.IsUrgent, x.CreatedAtUtc, x.Id })
                .IsDescending(false, false, true, false);
            alert.HasIndex(x => new { x.MemberId, x.CreatedAtUtc, x.Id }, "IX_Alerts_Urgent")
                .IsDescending(false, true, false)
                .HasFilter("[IsUrgent] = 1")
                .IncludeProperties(x => x.SubjectId);
            alert.HasIndex(x => new { x.MemberId, x.CreatedAtUtc, x.Id }, "IX_Alerts_Recent")
                .IsDescending(false, true, false)
                .IncludeProperties(x => new { x.Kind, x.SubjectId, x.Title, x.ActorId, x.IsSeen });
            // Every page counts these.
            alert.HasIndex(x => x.MemberId, "IX_Alerts_Unseen").HasFilter("[IsSeen] = 0");
        });

        modelBuilder.Entity<AlertEmailPreference>(preference =>
        {
            preference.ToTable("EmailPreferences");
            preference.HasKey(x => x.MemberId);
            preference.Property(x => x.MemberId).ValueGeneratedNever();
        });

        modelBuilder.Entity<QueuedAlertEmail>(email =>
        {
            email.ToTable("EmailQueue");
            email.Property(x => x.Id).ValueGeneratedNever();
            email.Property(x => x.Title).HasMaxLength(Alert.TitleMaxLength);
            email.HasIndex(x => x.AlertId).IsUnique();
            email.HasIndex(x => x.MemberId);
            email.HasIndex(x => new { x.DueAtUtc, x.CreatedAtUtc, x.Id });
        });
    }
}
