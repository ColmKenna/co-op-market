using CoopMarket.Api.Places;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Members.Data;

internal sealed class MembersDbContext(DbContextOptions<MembersDbContext> options) : DbContext(options)
{
    public const string Schema = "members";

    public DbSet<Member> Members => Set<Member>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Member>(member =>
        {
            member.Property(x => x.Id).ValueGeneratedNever();
            // OpenID Connect subjects are case-sensitive, and SQL Server usually isn't.
            member.Property(x => x.AccountId).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
            member.HasIndex(x => x.AccountId).IsUnique();
            member.Property(x => x.DisplayName).HasMaxLength(Member.DisplayNameMaxLength);
            member.ComplexProperty(x => x.Area, area => area.Property(x => x.Name).HasMaxLength(Area.NameMaxLength));
        });
    }
}
