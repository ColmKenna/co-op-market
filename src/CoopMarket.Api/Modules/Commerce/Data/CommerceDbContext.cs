using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Commerce.Data;

internal sealed class CommerceDbContext(DbContextOptions<CommerceDbContext> options) : DbContext(options)
{
    public const string Schema = "commerce";

    public DbSet<MemberRole> MemberRoles => Set<MemberRole>();
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<BusinessChange> BusinessChanges => Set<BusinessChange>();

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
            business.HasIndex(x => x.OwnerMemberId).IsUnique();
            business.HasIndex(x => x.IsComplete).HasFilter("[IsComplete] = 1");
            business.Property(x => x.Name).HasMaxLength(Business.NameMaxLength);
            business.Property(x => x.ContactEmail).HasMaxLength(Business.ContactEmailMaxLength);
            business.Property(x => x.VatNumber).HasMaxLength(Business.VatNumberMaxLength);
            business.Property(x => x.AddressLine1).HasMaxLength(Business.AddressLineMaxLength);
            business.Property(x => x.AddressLine2).HasMaxLength(Business.AddressLineMaxLength);
            business.Property(x => x.Place).HasMaxLength(Area.NameMaxLength);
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
            change.Property(x => x.Postcode).HasMaxLength(Business.PostcodeMaxLength);
        });
    }
}
