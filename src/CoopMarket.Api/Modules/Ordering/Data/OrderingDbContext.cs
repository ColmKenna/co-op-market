using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering.Data;

internal sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    public const string Schema = "ordering";
    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<CartLine> CartLines => Set<CartLine>();
    public DbSet<CreditSettings> CreditSettings => Set<CreditSettings>();
    public DbSet<BuyerAccount> BuyerAccounts => Set<BuyerAccount>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.Entity<CreditSettings>(settings =>
        {
            settings.HasKey(s => s.BusinessId);
            settings.Property(s => s.BusinessId).ValueGeneratedNever();
            settings.Property(s => s.CreditLimit).HasPrecision(12, 2);
        });
        model.Entity<BuyerAccount>(account =>
        {
            account.HasKey(a => new { a.BusinessId, a.BuyerId });
            account.HasIndex(a => a.BuyerId);
            account.Property(a => a.CreditLimit).HasPrecision(12, 2);
            account.ToTable(table => table.HasCheckConstraint("CK_BuyerAccounts_Limit",
                "([LimitChoice] = 2 AND [CreditLimit] >= 0) OR ([LimitChoice] <> 2 AND [CreditLimit] IS NULL)"));
        });
        model.Entity<Cart>(cart =>
        {
            cart.HasIndex(c => new { c.MemberId, c.Role }).IsUnique();
            cart.Property(c => c.Version).IsRowVersion();
            cart.HasMany(c => c.Lines).WithOne().HasForeignKey(l => l.CartId);
        });
        model.Entity<CartLine>(line =>
        {
            line.HasKey(l => new { l.CartId, l.ProductId });
            line.HasIndex(l => l.BusinessId);
            line.Property(l => l.Name).HasMaxLength(Product.NameLimit);
            line.Property(l => l.Unit).HasMaxLength(Product.UnitLimit);
            line.Property(l => l.PriceSeen).HasPrecision(12, 2);
            line.ToTable(table => table.HasCheckConstraint("CK_CartLines_Quantity", "[Quantity] >= 1"));
        });
    }
}

/// <summary>What a member means to buy in one of their roles. Every role has a cart of its own.</summary>
internal sealed class Cart
{
    /// <summary>Keeps the work of showing a cart, and later of ordering it, within bounds.</summary>
    public const int LineLimit = 100;

    public Guid Id { get; init; }
    public Guid MemberId { get; init; }
    public CommerceRole Role { get; init; }
    public DateTimeOffset ChangedAtUtc { get; set; }
    public byte[] Version { get; init; } = [];
    public List<CartLine> Lines { get; } = [];
}

internal sealed class CartLine
{
    public Guid CartId { get; init; }
    public Guid ProductId { get; init; }
    public Guid BusinessId { get; init; }

    /// <summary>The name and unit when it was added, to say what is gone after the seller withdraws it.</summary>
    public required string Name { get; init; }

    public required string Unit { get; init; }
    public int Quantity { get; set; }

    /// <summary>The price for each unit, as the buyer saw it when they last set the quantity.</summary>
    public decimal PriceSeen { get; set; }

    public DateTimeOffset AddedAtUtc { get; init; }
}
