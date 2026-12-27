using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CoopMarket.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>, IDataProtectionKeyContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();
    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    public DbSet<DeletionNotice> DeletionNotices => Set<DeletionNotice>();
    public DbSet<SecretRevealRecord> SecretRevealRecords => Set<SecretRevealRecord>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SynchronizeNormalizedFullNames();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        SynchronizeNormalizedFullNames();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(x => x.NormalizedFullName).HasMaxLength(ApplicationUser.MaxNormalizedFullNameLength);
            entity.HasIndex(x => x.NormalizedFullName).HasDatabaseName("FullNameIndex");
        });

        builder.Entity<IdentityUserClaim<string>>(entity =>
        {
            entity.Property(x => x.ClaimType).HasMaxLength(450);
            entity.HasIndex(x => new { x.ClaimType, x.UserId });
        });

        builder.Entity<AuditLogEntry>(entity =>
        {
            // Rejects deletions, and changes other than replacing the name of a deleted account. A migration creates it.
            entity.ToTable(table => table.HasTrigger("TR_AuditLogEntries_Permanent"));
            entity.Property(x => x.ActorSubjectId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Category).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Action).HasMaxLength(450).IsRequired();
            entity.Property(x => x.CorrelationId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.TargetId).HasMaxLength(450);
            entity.Property(x => x.TargetName).HasMaxLength(AuditLogEntry.MaxTargetNameLength);
            entity.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.ReasonCode).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.Timestamp);
            entity.HasIndex(x => new { x.ActorSubjectId, x.Timestamp });
            entity.HasIndex(x => new { x.TargetId, x.Timestamp });
            entity.HasIndex(x => x.TargetName);
            entity.HasIndex(x => new { x.Category, x.Action, x.Timestamp });
            entity.HasIndex(x => new { x.Outcome, x.Timestamp });
            entity.HasIndex(x => new { x.Action, x.Timestamp });
            entity.HasIndex(x => x.CorrelationId);
        });

        builder.Entity<ConsentRecord>(entity =>
        {
            entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
            entity.Property(x => x.NoticeVersion).HasMaxLength(30);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
        });

        builder.Entity<DeletionNotice>(entity =>
        {
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Email).HasMaxLength(256);
            entity.HasIndex(x => x.DueAtUtc);
        });

        builder.Entity<SecretRevealRecord>(entity =>
        {
            entity.ToTable("SecretRevealRecords");
            entity.Property(x => x.HandleDigest).HasColumnType("binary(32)").IsRequired();
            entity.Property(x => x.ActorSubjectId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Purpose).HasMaxLength(64).IsRequired();
            entity.Property(x => x.TargetId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProtectedPayload).IsRequired();
            entity.HasIndex(x => x.HandleDigest).IsUnique();
            entity.HasIndex(x => x.ActorSubjectId);
            entity.HasIndex(x => x.ExpiresUtc);
        });
    }

    private void SynchronizeNormalizedFullNames()
    {
        foreach (EntityEntry<ApplicationUser> entry in ChangeTracker.Entries<ApplicationUser>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                string? normalized = ApplicationUser.NormalizeFullName(entry.Entity.FullName);
                if (!string.Equals(entry.Entity.NormalizedFullName, normalized, StringComparison.Ordinal))
                {
                    entry.Entity.NormalizedFullName = normalized;
                }
            }
        }
    }
}