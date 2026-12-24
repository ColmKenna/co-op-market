using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Web.Sessions.Data;

internal sealed class SessionsDbContext(DbContextOptions<SessionsDbContext> options) : DbContext(options)
{
    public const string Schema = "website";

    public DbSet<EndedSession> EndedSessions => Set<EndedSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<EndedSession>(session =>
        {
            session.HasKey(x => x.Key);
            // OpenID Connect IDs are case-sensitive, and SQL Server usually isn't.
            session.Property(x => x.Key).HasMaxLength(300).UseCollation("Latin1_General_100_BIN2");
            session.HasIndex(x => x.EndedAtUtc);
        });
    }
}
