using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts.Data;

internal sealed class AlertsDbContext(DbContextOptions<AlertsDbContext> options) : DbContext(options)
{
    public const string Schema = "alerts";

    public DbSet<Alert> Alerts => Set<Alert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Alert>(alert =>
        {
            alert.Property(x => x.Id).ValueGeneratedNever();
            alert.Property(x => x.Title).HasMaxLength(Alert.TitleMaxLength);
            alert.HasIndex(x => new { x.MemberId, x.CreatedAtUtc });
            // Every page counts these.
            alert.HasIndex(x => x.MemberId, "IX_Alerts_Unseen").HasFilter("[IsSeen] = 0");
        });
    }
}
