using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members.Data;

internal sealed class MembersDbContext(DbContextOptions<MembersDbContext> options) : DbContext(options)
{
    public const string Schema = "members";

    /// <summary>Rejects changes and deletions. The migration creates it.</summary>
    public const string PermanentTrigger = "TR_EvidenceViews_Permanent";

    private const int AccountIdMaxLength = 255;

    // OpenID Connect subjects are case-sensitive, and SQL Server usually isn't.
    private const string AccountIdCollation = "Latin1_General_100_BIN2";

    public DbSet<Member> Members => Set<Member>();
    public DbSet<Verification> Verifications => Set<Verification>();
    public DbSet<EvidencePicture> EvidencePictures => Set<EvidencePicture>();
    public DbSet<EvidenceView> EvidenceViews => Set<EvidenceView>();
    public DbSet<Suspension> Suspensions => Set<Suspension>();
    public DbSet<Vouch> Vouches => Set<Vouch>();
    public DbSet<Block> Blocks => Set<Block>();
    public DbSet<Departure> Departures => Set<Departure>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutgoingAlerts();

        modelBuilder.Entity<Member>(member =>
        {
            member.Property(x => x.Id).ValueGeneratedNever();
            member.Property(x => x.AccountId).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            member.HasIndex(x => x.AccountId).IsUnique();
            member.Property(x => x.DisplayName).HasMaxLength(Member.DisplayNameMaxLength);
            member.ComplexProperty(x => x.Area, area => area.Property(x => x.Name).HasMaxLength(Area.NameMaxLength));
        });

        modelBuilder.Entity<Verification>(verification =>
        {
            // Nothing that was sent outlives the decision, whatever the code does.
            verification.ToTable(table => table.HasCheckConstraint(
                "CK_Verifications_NameOnlyWhilePending", $"[Status] = {(int)VerificationStatus.Pending} OR [FullName] IS NULL"));
            verification.Property(x => x.Id).ValueGeneratedNever();
            verification.Property(x => x.Place).HasMaxLength(Area.NameMaxLength);
            verification.Property(x => x.Reason).HasMaxLength(Verification.ReasonMaxLength);
            verification.Property(x => x.DecidedBy).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            verification.Property(x => x.Version).IsRowVersion();
            verification.HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId);
            // One submission waits at a time.
            verification.HasIndex(x => x.MemberId).IsUnique().HasFilter($"[Status] = {(int)VerificationStatus.Pending}")
                .HasDatabaseName("IX_Verifications_OnePending");
            verification.HasIndex(x => new { x.MemberId, x.Status });
            verification.HasIndex(x => new { x.Status, x.SentAtUtc });
        });

        modelBuilder.Entity<EvidencePicture>(picture =>
        {
            picture.Property(x => x.Id).ValueGeneratedNever();
            picture.HasOne<Verification>().WithMany(x => x.Pictures).HasForeignKey(x => x.VerificationId);
        });

        modelBuilder.Entity<Vouch>(vouch =>
        {
            vouch.ToTable(table => table.HasCheckConstraint("CK_Vouches_NotOneself", "[AuthorId] <> [SubjectId]"));
            vouch.HasKey(x => new { x.SubjectId, x.AuthorId });
            vouch.HasIndex(x => new { x.SubjectId, x.CreatedAtUtc, x.AuthorId })
                .IsDescending(false, true, false);
            // SQL Server allows only one path that deletes by itself, so the code deletes them when a member leaves.
            vouch.HasOne<Member>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
            vouch.HasOne<Member>().WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Block>(block =>
        {
            block.ToTable(table => table.HasCheckConstraint("CK_Blocks_NotOneself", "[BlockerId] <> [BlockedId]"));
            block.HasKey(x => new { x.BlockerId, x.BlockedId });
            // The code deletes them when a member leaves, as it does vouches.
            block.HasOne<Member>().WithMany().HasForeignKey(x => x.BlockerId).OnDelete(DeleteBehavior.Restrict);
            block.HasOne<Member>().WithMany().HasForeignKey(x => x.BlockedId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Departure>(departure =>
        {
            departure.HasKey(x => x.AccountId);
            departure.Property(x => x.AccountId).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            departure.HasIndex(x => x.MemberId);
            departure.HasIndex(x => new { x.FinishedAtUtc, x.DeleteAtUtc });
        });

        // Not tied to the member, because it is kept when they delete their account.
        modelBuilder.Entity<Suspension>(suspension =>
        {
            suspension.Property(x => x.Id).ValueGeneratedNever();
            suspension.Property(x => x.Reason).HasMaxLength(Suspension.TextMaxLength);
            suspension.Property(x => x.PrivateNote).HasMaxLength(Suspension.TextMaxLength);
            suspension.Property(x => x.StartedBy).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            suspension.Property(x => x.EndedBy).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            suspension.Property(x => x.Version).IsRowVersion();
            // One suspension runs at a time.
            suspension.HasIndex(x => x.MemberId).IsUnique().HasFilter("[EndedAtUtc] IS NULL")
                .HasDatabaseName("IX_Suspensions_OneRunning");
            suspension.HasIndex(x => new { x.MemberId, x.StartedAtUtc });
            suspension.HasIndex(x => x.EndedAtUtc);
            suspension.HasIndex(x => x.MustApply).HasFilter("[MustApply] = 1");
        });

        modelBuilder.Entity<EvidenceView>(view =>
        {
            view.ToTable(table => table.HasTrigger(PermanentTrigger));
            view.Property(x => x.AccountId).HasMaxLength(AccountIdMaxLength).UseCollation(AccountIdCollation);
            view.HasIndex(x => x.VerificationId);
        });
    }
}
