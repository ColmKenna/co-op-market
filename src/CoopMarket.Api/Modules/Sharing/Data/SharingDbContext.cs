using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing.Data;

internal sealed class SharingDbContext(DbContextOptions<SharingDbContext> options) : DbContext(options)
{
    public const string Schema = "sharing";

    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<ListingPhoto> Photos => Set<ListingPhoto>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutgoingAlerts();

        modelBuilder.Entity<Listing>(listing =>
        {
            listing.Property(x => x.Id).ValueGeneratedNever();
            listing.Property(x => x.Title).HasMaxLength(Listing.TitleMaxLength);
            listing.Property(x => x.Description).HasMaxLength(Listing.DescriptionMaxLength);
            listing.Property(x => x.Quantity).HasMaxLength(Listing.QuantityMaxLength);
            listing.Property(x => x.AvailabilityDescription).HasMaxLength(Listing.AvailabilityDescriptionMaxLength);
            listing.ComplexProperty(x => x.Area, area => area.Property(x => x.Name).HasMaxLength(Area.NameMaxLength));
            listing.HasMany(x => x.Photos).WithOne().HasForeignKey(x => x.ListingId);
            listing.HasIndex(x => new { x.MemberId, x.PublishedAtUtc });
            listing.HasIndex(x => new { x.IsHidden, x.Area.Latitude, x.Area.Longitude })
                .HasDatabaseName("IX_Listings_NearbyAvailable")
                .HasFilter("[IsAvailable] = 1")
                .IncludeProperties(x => new
                {
                    x.MemberId,
                    x.Kind,
                    x.Title,
                    x.Quantity,
                    x.UseBy,
                    x.AvailabilityDescription,
                    x.Area.Name,
                    x.PromisedTo,
                    x.IsOnLoan,
                    x.PublishedAtUtc
                });
        });

        modelBuilder.Entity<ListingPhoto>(photo =>
        {
            photo.Property(x => x.Id).ValueGeneratedNever();
            photo.HasIndex(x => new { x.ListingId, x.Position });
        });
    }
}
