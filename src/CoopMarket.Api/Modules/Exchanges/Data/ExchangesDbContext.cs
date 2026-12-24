using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges.Data;

internal sealed class ExchangesDbContext(DbContextOptions<ExchangesDbContext> options) : DbContext(options)
{
    public const string Schema = "exchanges";

    public DbSet<ListingRequest> Requests => Set<ListingRequest>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutgoingAlerts();

        modelBuilder.Entity<ListingRequest>(request =>
        {
            request.Property(x => x.Id).ValueGeneratedNever();
            request.Property(x => x.ListingTitle).HasMaxLength(Listing.TitleMaxLength);
            request.Property(x => x.Purpose).HasMaxLength(ListingRequest.PurposeMaxLength);
            request.Property(x => x.Timing).HasMaxLength(ListingRequest.TimingMaxLength);
            request.Property(x => x.Version).IsRowVersion();
            // One open request for a listing at a time. Also finds a listing's open requests.
            request.HasIndex(x => new { x.ListingId, x.SeekerId }).IsUnique().HasFilter($"[Status] = {(int)RequestStatus.Open}");
            request.HasIndex(x => x.ExpiresAtUtc).HasFilter($"[Status] = {(int)RequestStatus.Open}");
            request.HasIndex(x => x.SeekerId);
            request.HasIndex(x => x.SharerId);
        });
    }
}
