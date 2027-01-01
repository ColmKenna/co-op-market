using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CoopMarket.Api.Modules.Ordering.Data;

internal sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    public const string Schema = "ordering";
    private const string OrderNumbers = "OrderNumbers";

    /// <summary>Enough for the highest price times the highest quantity.</summary>
    private const int AmountDigits = 28;

    /// <summary>A town with its county.</summary>
    private const int TownLimit = 160;
    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<CartLine> CartLines => Set<CartLine>();
    public DbSet<CreditSettings> CreditSettings => Set<CreditSettings>();
    public DbSet<BuyerAccount> BuyerAccounts => Set<BuyerAccount>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<DocumentEmail> DocumentEmails => Set<DocumentEmail>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<SellerLedger> SellerLedgers => Set<SellerLedger>();
    public DbSet<SavedAddress> SavedAddresses => Set<SavedAddress>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.Entity<CreditSettings>(settings =>
        {
            settings.HasKey(s => s.BusinessId);
            settings.Property(s => s.BusinessId).ValueGeneratedNever();
            settings.Property(s => s.CreditLimit).HasPrecision(12, 2);
            settings.Property(s => s.PaymentInstructions).HasMaxLength(Invoice.InstructionsLimit);
        });
        model.Entity<BuyerAccount>(account =>
        {
            account.HasKey(a => new { a.BusinessId, a.BuyerId });
            account.HasIndex(a => a.BuyerId);
            account.HasIndex(a => new { a.BusinessId, a.CreatedAtUtc, a.BuyerId }).IsDescending(false, true, false);
            account.HasIndex(a => a.AtRiskSinceUtc).HasFilter("[AtRiskSinceUtc] IS NOT NULL");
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
        model.AddOutgoingAlerts();
        ConfigureOrders(model);
        model.Entity<SellerLedger>(ledger =>
        {
            ledger.HasKey(l => l.BusinessId);
            ledger.Property(l => l.BusinessId).ValueGeneratedNever();
        });
        model.Entity<SavedAddress>(address =>
        {
            address.HasKey(a => new { a.MemberId, a.Role });
            address.Property(a => a.Name).HasMaxLength(DeliveryAddress.NameLimit);
            address.Property(a => a.Phone).HasMaxLength(Business.PhoneMaxLength);
            address.Property(a => a.Line1).HasMaxLength(DeliveryAddress.LineLimit);
            address.Property(a => a.Line2).HasMaxLength(DeliveryAddress.LineLimit);
            address.Property(a => a.Town).HasMaxLength(DeliveryAddress.LineLimit);
            address.Property(a => a.County).HasMaxLength(DeliveryAddress.CountyLimit);
            address.Property(a => a.Postcode).HasMaxLength(Business.PostcodeMaxLength);
        });
    }

    private static void ConfigureOrders(ModelBuilder model)
    {
        model.HasSequence<long>(OrderNumbers).StartsAt(10001);
        model.Entity<Order>(order =>
        {
            order.Property(o => o.Number).HasDefaultValueSql($"NEXT VALUE FOR [{Schema}].[{OrderNumbers}]");
            order.HasIndex(o => new { o.BusinessId, o.Status, o.PlacedAtUtc, o.Number });
            order.HasIndex(o => new { o.BuyerId, o.Status, o.PlacedAtUtc, o.Number });
            order.HasIndex(o => o.Number).IsUnique();
            order.HasIndex(o => new { o.BuyerId, o.CheckoutId, o.BusinessId }).IsUnique();
            order.HasIndex(o => new { o.BuyerId, o.PlacedAtUtc, o.Number });
            order.HasIndex(o => new { o.BusinessId, o.PlacedAtUtc, o.Number });
            order.HasIndex(o => o.GroupOrderId).HasFilter("[GroupOrderId] IS NOT NULL");
            order.HasIndex(o => o.BuyerLeftAtUtc).HasFilter("[BuyerLeftAtUtc] IS NOT NULL");
            order.HasIndex(o => o.SellerLeftAtUtc).HasFilter("[SellerLeftAtUtc] IS NOT NULL");
            order.Property(o => o.GroupName).HasMaxLength(BuyingGroup.NameLimit);
            order.Property(o => o.Reference).HasMaxLength(Order.ReferenceLimit);
            order.Property(o => o.Goods).HasPrecision(AmountDigits, 2);
            order.Property(o => o.DeliveryFee).HasPrecision(12, 2);
            order.Property(o => o.Net).HasPrecision(AmountDigits, 2);
            order.Property(o => o.Vat).HasPrecision(AmountDigits, 2);
            order.Property(o => o.Total).HasPrecision(AmountDigits, 2);
            order.Property(o => o.Version).IsRowVersion();
            order.ComplexProperty(o => o.Seller, ConfigureParty);
            order.ComplexProperty(o => o.Buyer, ConfigureParty);
            order.ComplexProperty(o => o.DeliverTo, address =>
            {
                address.Property(a => a.Name).HasMaxLength(DeliveryAddress.NameLimit);
                address.Property(a => a.Phone).HasMaxLength(Business.PhoneMaxLength);
                address.Property(a => a.Line1).HasMaxLength(DeliveryAddress.LineLimit);
                address.Property(a => a.Line2).HasMaxLength(DeliveryAddress.LineLimit);
                address.Property(a => a.Town).HasMaxLength(DeliveryAddress.LineLimit);
                address.Property(a => a.County).HasMaxLength(DeliveryAddress.CountyLimit);
                address.Property(a => a.Postcode).HasMaxLength(Business.PostcodeMaxLength);
            });
            order.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
            order.Property(o => o.Courier).HasMaxLength(Order.CourierLimit);
            order.Property(o => o.Tracking).HasMaxLength(Order.TrackingLimit);
            order.Property(o => o.CancelReason).HasMaxLength(Order.ReasonLimit);
            order.HasMany(o => o.Steps).WithOne().HasForeignKey(s => s.OrderId);
            order.HasIndex(o => new { o.Status, o.DeliveredOn });
            order.HasOne(o => o.Dispute).WithOne().HasForeignKey<Dispute>(d => d.OrderId);
            order.HasMany(o => o.Withdrawals).WithOne().HasForeignKey(w => w.OrderId);
            order.HasMany(o => o.Vats).WithOne().HasForeignKey(v => v.OrderId);
            order.HasMany(o => o.Payments).WithOne().HasForeignKey(p => p.OrderId);
            order.HasMany(o => o.CreditNotes).WithOne().HasForeignKey(n => n.OrderId);
            order.HasOne(o => o.Invoice).WithOne().HasForeignKey<Invoice>(i => i.OrderId);
        });
        model.Entity<OrderLine>(line =>
        {
            line.ToTable("OrderLines");
            line.HasKey(l => new { l.OrderId, l.Position });
            line.Property(l => l.Name).HasMaxLength(Product.NameLimit);
            line.Property(l => l.Sku).HasMaxLength(Product.SkuLimit);
            line.Property(l => l.Unit).HasMaxLength(Product.UnitLimit);
            line.Property(l => l.UnitPrice).HasPrecision(12, 2);
            line.Property(l => l.VatRate).HasPrecision(5, 2);
            line.Property(l => l.Total).HasPrecision(AmountDigits, 2);
        });
        model.Entity<OrderStep>(step =>
        {
            step.ToTable("OrderSteps");
            step.HasKey(s => new { s.OrderId, s.Status });
        });
        model.Entity<OrderVat>(vat =>
        {
            vat.ToTable("OrderVats");
            vat.HasKey(v => new { v.OrderId, v.Rate });
            vat.Property(v => v.Rate).HasPrecision(5, 2);
            vat.Property(v => v.Net).HasPrecision(AmountDigits, 2);
            vat.Property(v => v.Amount).HasPrecision(AmountDigits, 2);
        });
        model.Entity<Invoice>(invoice =>
        {
            invoice.HasKey(i => i.OrderId);
            invoice.HasIndex(i => new { i.BusinessId, i.Number }).IsUnique();
            invoice.HasIndex(i => new { i.BusinessId, i.BuyerId, i.Status });
            invoice.HasIndex(i => new { i.BuyerId, i.Status });
            invoice.HasIndex(i => new { i.Status, i.LateAfter });
            string open = $"[Status] IN ({string.Join(", ", Invoice.OpenStatuses.Select(s => (int)s))}) AND [IsDisputed] = 0";
            invoice.HasIndex(i => new { i.LateAfter, i.BusinessId, i.BuyerId }).HasFilter(open)
                .IncludeProperties(i => new { i.OverdueAtUtc, i.HoldSuggestedAtUtc });
            invoice.HasIndex(i => new { i.BusinessId, i.BuyerId, i.LateAfter }).HasFilter(open);
            invoice.Property(i => i.Total).HasPrecision(AmountDigits, 2);
            invoice.Property(i => i.Paid).HasPrecision(AmountDigits, 2);
            invoice.Property(i => i.Credited).HasPrecision(AmountDigits, 2);
            invoice.Property(i => i.PaymentInstructions).HasMaxLength(Invoice.InstructionsLimit);
        });
        ConfigureSettlement(model);
        model.Entity<Dispute>(dispute =>
        {
            dispute.ToTable("Disputes");
            dispute.HasKey(d => d.OrderId);
            dispute.HasIndex(d => d.LastMessageAtUtc).HasFilter("[ClosedAtUtc] IS NULL");
            dispute.HasMany(d => d.Messages).WithOne().HasForeignKey(m => m.OrderId);
        });
        model.Entity<DisputeMessage>(message =>
        {
            message.ToTable("DisputeMessages");
            message.HasKey(m => new { m.OrderId, m.Id });
            message.HasIndex(m => new { m.OrderId, m.SentAtUtc }).IncludeProperties(m => m.IsFromBuyer);
            message.Property(m => m.Id).ValueGeneratedNever();
            message.Property(m => m.Text).HasMaxLength(DisputeMessage.TextLimit);
        });
        model.Entity<Withdrawal>(withdrawal =>
        {
            withdrawal.ToTable("Withdrawals");
            withdrawal.HasKey(w => new { w.OrderId, w.Id });
            withdrawal.Property(w => w.Id).ValueGeneratedNever();
        });
        model.Entity<Rating>(rating =>
        {
            rating.ToTable(table => table.HasCheckConstraint("CK_Ratings_Stars", $"[Stars] BETWEEN 1 AND {Rating.Best}"));
            rating.Property(r => r.Id).ValueGeneratedNever();
            rating.HasIndex(r => new { r.OrderId, r.IsByBuyer }).IsUnique();
            rating.HasIndex(r => new { r.BusinessId, r.SellerRole, r.Month, r.Id }).IsDescending(false, false, true, false)
                .HasFilter("[IsByBuyer] = 1 AND [RemovedAtUtc] IS NULL").IncludeProperties(r => r.Stars);
            rating.HasIndex(r => new { r.BuyerId, r.Month, r.Id }).IsDescending(false, true, false)
                .HasFilter("[IsByBuyer] = 0 AND [RemovedAtUtc] IS NULL").IncludeProperties(r => r.Stars);
            rating.HasIndex(r => r.AuthorId);
            rating.Property(r => r.Text).HasMaxLength(Rating.TextLimit);
            rating.HasOne<Order>().WithMany().HasForeignKey(r => r.OrderId);
        });
    }

    private static void ConfigureSettlement(ModelBuilder model)
    {
        model.Entity<Payment>(payment =>
        {
            payment.ToTable("Payments", table => table.HasCheckConstraint("CK_Payments_Amount", "[Amount] > 0"));
            payment.HasKey(p => new { p.OrderId, p.Id });
            payment.Property(p => p.Id).ValueGeneratedNever();
            payment.Property(p => p.Amount).HasPrecision(AmountDigits, 2);
            payment.Property(p => p.Reference).HasMaxLength(Payment.ReferenceLimit);
            payment.Property(p => p.Notes).HasMaxLength(Payment.NotesLimit);
            payment.Property(p => p.UndoReason).HasMaxLength(Payment.ReasonLimit);
        });
        model.Entity<CreditNote>(note =>
        {
            note.ToTable("CreditNotes", table => table.HasCheckConstraint("CK_CreditNotes_Total", "[Total] > 0"));
            note.HasKey(n => new { n.OrderId, n.Id });
            note.Property(n => n.Id).ValueGeneratedNever();
            note.HasIndex(n => new { n.BusinessId, n.Number }).IsUnique();
            note.Property(n => n.Total).HasPrecision(AmountDigits, 2);
            note.Property(n => n.Reason).HasMaxLength(CreditNote.StoredReasonLimit);
            note.HasMany(n => n.Vats).WithOne().HasForeignKey(v => new { v.OrderId, v.CreditNoteId });
        });
        model.Entity<CreditNoteVat>(vat =>
        {
            vat.ToTable("CreditNoteVats");
            vat.HasKey(v => new { v.OrderId, v.CreditNoteId, v.Rate });
            vat.Property(v => v.Rate).HasPrecision(5, 2);
            vat.Property(v => v.Net).HasPrecision(AmountDigits, 2);
            vat.Property(v => v.Amount).HasPrecision(AmountDigits, 2);
        });
        model.Entity<DocumentEmail>(email =>
        {
            email.Property(e => e.Id).ValueGeneratedNever();
            email.HasIndex(e => new { e.DueAtUtc, e.Id });
            email.HasOne<Order>().WithMany().HasForeignKey(e => e.OrderId);
        });
    }

    private static void ConfigureParty(ComplexPropertyBuilder<Party> party)
    {
        party.Property(p => p.Name).HasMaxLength(Business.NameMaxLength);
        party.Property(p => p.AddressLine1).HasMaxLength(Business.AddressLineMaxLength);
        party.Property(p => p.AddressLine2).HasMaxLength(Business.AddressLineMaxLength);
        party.Property(p => p.Town).HasMaxLength(TownLimit);
        party.Property(p => p.Postcode).HasMaxLength(Business.PostcodeMaxLength);
        party.Property(p => p.VatNumber).HasMaxLength(Business.VatNumberMaxLength);
        party.Property(p => p.Email).HasMaxLength(Business.ContactEmailMaxLength);
        party.Property(p => p.Phone).HasMaxLength(Business.PhoneMaxLength);
    }
}

/// <summary>What a member means to buy in one of their roles. Every role has a cart of its own.</summary>
internal sealed class Cart
{
    /// <summary>Keeps the work of showing a cart, and later of ordering it, within bounds.</summary>
    public const int LineLimit = 100;

    /// <summary>How long after the last change a cart expires. The buyer can then reopen it, and nothing is lost.</summary>
    public const int DaysToExpire = 30;

    /// <summary>How long after it expired it can be reopened. After that, only what can still be bought is copied.</summary>
    public const int DaysToReopen = 60;

    public Guid Id { get; init; }
    public Guid MemberId { get; init; }
    public CommerceRole Role { get; init; }
    /// <summary>Any change makes an expired cart active again.</summary>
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
