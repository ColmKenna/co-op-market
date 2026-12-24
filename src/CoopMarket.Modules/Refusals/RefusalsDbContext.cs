using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Modules.Refusals;

public sealed class RefusalsDbContext(DbContextOptions<RefusalsDbContext> options) : DbContext(options)
{
    public const string Schema = "security";
    public const int AccountIdMaxLength = 450;
    public const int SiteMaxLength = 100;
    public const int MethodMaxLength = 20;
    public const int AddressMaxLength = 2048;
    public const int TraceIdMaxLength = 100;

    /// <summary>Rejects changes and deletions. The migration creates it.</summary>
    public const string PermanentTrigger = "TR_RefusedRequests_Permanent";

    public DbSet<RefusedRequest> RefusedRequests => Set<RefusedRequest>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<RefusedRequest>(refused =>
        {
            refused.ToTable(table => table.HasTrigger(PermanentTrigger));
            // OpenID Connect IDs are case-sensitive, and SQL Server usually isn't.
            refused.Property(x => x.AccountId).HasMaxLength(AccountIdMaxLength).UseCollation("Latin1_General_100_BIN2");
            refused.Property(x => x.Site).HasMaxLength(SiteMaxLength);
            refused.Property(x => x.Method).HasMaxLength(MethodMaxLength);
            refused.Property(x => x.Address).HasMaxLength(AddressMaxLength);
            refused.Property(x => x.TraceId).HasMaxLength(TraceIdMaxLength);
            refused.HasIndex(x => x.RefusedAtUtc);
            refused.HasIndex(x => new { x.AccountId, x.RefusedAtUtc });
        });
    }
}
