using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Sharing.Data;

internal sealed class SharingDbContext(DbContextOptions<SharingDbContext> options) : DbContext(options)
{
    public const string Schema = "sharing";

    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<ListingPhoto> Photos => Set<ListingPhoto>();
    public DbSet<ListingInterest> Interests => Set<ListingInterest>();
    public DbSet<CommunityProject> Projects => Set<CommunityProject>();
    public DbSet<VolunteerCommitment> VolunteerCommitments => Set<VolunteerCommitment>();
    public DbSet<ProjectReview> ProjectReviews => Set<ProjectReview>();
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

        modelBuilder.Entity<ListingInterest>(interest =>
        {
            interest.HasKey(x => new { x.ListingId, x.MemberId });
            interest.HasOne<Listing>().WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Cascade);
            interest.HasIndex(x => new { x.MemberId, x.CreatedAtUtc });
        });

        modelBuilder.Entity<CommunityProject>(project =>
        {
            project.Property(x => x.Id).ValueGeneratedNever();
            project.Property(x => x.Title).HasMaxLength(CommunityProject.TitleMaxLength);
            project.Property(x => x.Description).HasMaxLength(CommunityProject.DescriptionMaxLength);
            project.ComplexProperty(x => x.Area, area => area.Property(x => x.Name).HasMaxLength(Area.NameMaxLength));
            project.Property(x => x.Version).IsRowVersion();
            project.HasMany(x => x.Commitments).WithOne().HasForeignKey(x => x.ProjectId);
            project.HasMany(x => x.Reviews).WithOne().HasForeignKey(x => x.ProjectId);
            project.HasIndex(x => new { x.OrganiserId, x.PublishedAtUtc });
            project.HasIndex(x => new { x.IsHidden, x.Status, x.ProjectDate, x.Area.Latitude, x.Area.Longitude })
                .HasDatabaseName("IX_Projects_Nearby")
                .IncludeProperties(x => new
                {
                    x.OrganiserId,
                    x.Title,
                    x.Area.Name,
                    x.VolunteersNeeded,
                    x.CommittedCount,
                    x.PublishedAtUtc
                });
        });

        modelBuilder.Entity<VolunteerCommitment>(commitment =>
        {
            commitment.Property(x => x.Id).ValueGeneratedNever();
            commitment.Property(x => x.Note).HasMaxLength(VolunteerCommitment.NoteMaxLength);
            commitment.HasIndex(x => new { x.ProjectId, x.MemberId }).IsUnique();
            commitment.HasIndex(x => new { x.MemberId, x.Status, x.CreatedAtUtc });
        });

        modelBuilder.Entity<ProjectReview>(review =>
        {
            review.HasKey(x => new { x.ProjectId, x.AuthorId, x.SubjectId });
            review.Property(x => x.Comment).HasMaxLength(ProjectReview.CommentMaxLength);
            review.HasIndex(x => new { x.SubjectId, x.CreatedAtUtc });
            review.HasIndex(x => new { x.AuthorId, x.CreatedAtUtc });
        });
    }
}
