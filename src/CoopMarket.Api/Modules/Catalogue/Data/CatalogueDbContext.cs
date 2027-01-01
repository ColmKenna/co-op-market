using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Commerce.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue.Data;

internal sealed class CatalogueDbContext(DbContextOptions<CatalogueDbContext> options) : DbContext(options)
{
    public const string Schema = "catalogue";
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();
    public DbSet<RestockRequest> RestockRequests => Set<RestockRequest>();
    public DbSet<DeliverySettings> DeliverySettings => Set<DeliverySettings>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<BuyingGroupMessage> BuyingGroupMessages => Set<BuyingGroupMessage>();
    public DbSet<BuyingGroup> BuyingGroups => Set<BuyingGroup>();
    public DbSet<BuyingGroupMember> BuyingGroupMembers => Set<BuyingGroupMember>();
    public DbSet<BulkPurchaseRequest> BulkPurchaseRequests => Set<BulkPurchaseRequest>();
    public DbSet<BulkPurchaseRequestTarget> BulkPurchaseRequestTargets => Set<BulkPurchaseRequestTarget>();
    public DbSet<SellerGroupOffer> SellerGroupOffers => Set<SellerGroupOffer>();
    public DbSet<BuyingGroupOfferVote> BuyingGroupOfferVotes => Set<BuyingGroupOfferVote>();
    public DbSet<BuyingGroupCommitment> BuyingGroupCommitments => Set<BuyingGroupCommitment>();
    public DbSet<GroupOrder> GroupOrders => Set<GroupOrder>();
    public DbSet<GroupOrderManifest> GroupOrderManifests => Set<GroupOrderManifest>();
    public DbSet<DismissedGroupSuggestion> DismissedGroupSuggestions => Set<DismissedGroupSuggestion>();
    public DbSet<CategoryVisit> CategoryVisits => Set<CategoryVisit>();
    public DbSet<ProductChange> ProductChanges => Set<ProductChange>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.AddOutgoingAlerts(Alert.TitleMaxLength);
        model.Entity<BuyingGroup>(group =>
        {
            group.Property(g => g.Name).HasMaxLength(BuyingGroup.NameLimit);
            group.Property(g => g.Scope).HasMaxLength(32);
            group.Property(g => g.TargetPrice).HasPrecision(12, 2);
            group.HasIndex(g => g.OrganiserId);
            group.HasIndex(g => new { g.Status, g.Deadline, g.Id });
            group.HasIndex(g => new { g.Status, g.ClosedAtUtc, g.Id })
                .HasFilter("[ArchivedAtUtc] IS NULL AND [ClosedAtUtc] IS NOT NULL");
            group.HasOne<Category>().WithMany().HasForeignKey(g => g.CategoryId).OnDelete(DeleteBehavior.Restrict);
            group.ToTable(table =>
            {
                table.HasCheckConstraint("CK_BuyingGroups_Target", "[TargetSize] >= 2");
                table.HasCheckConstraint("CK_BuyingGroups_TargetPrice", "[TargetPrice] IS NULL OR [TargetPrice] > 0");
            });
        });
        model.Entity<BuyingGroupMessage>(message =>
        {
            message.Property(m => m.Text).HasMaxLength(BuyingGroupMessage.Limit);
            message.HasOne<BuyingGroup>().WithMany().HasForeignKey(m => m.GroupId);
            message.HasIndex(m => new { m.GroupId, m.Id });
            message.HasIndex(m => new { m.AuthorId, m.GroupId });
        });
        model.Entity<BuyingGroupMember>(member =>
        {
            member.HasKey(m => new { m.GroupId, m.MemberId });
            member.HasIndex(m => new { m.MemberId, m.PendingAction });
            member.HasOne(m => m.Group).WithMany(g => g.Members).HasForeignKey(m => m.GroupId);
            member.Property(m => m.Quantity).HasDefaultValue(1);
            member.Property(m => m.Version).IsRowVersion();
            member.ToTable(table => table.HasCheckConstraint("CK_BuyingGroupMembers_Quantity", "[Quantity] >= 1"));
        });
        model.Entity<BulkPurchaseRequest>(request =>
        {
            request.Property(r => r.Scope).HasMaxLength(32);
            request.Property(r => r.TargetPrice).HasPrecision(12, 2);
            request.HasIndex(r => r.GroupId).IsUnique();
            request.HasIndex(r => new { r.ResponseDeadline, r.Id }).HasFilter("[DeadlineCheckedAtUtc] IS NULL");
            request.HasIndex(r => new { r.VotingClosesAtUtc, r.Id })
                .HasFilter("[VotingFinalisedAtUtc] IS NULL AND [VotingClosesAtUtc] IS NOT NULL");
            request.HasIndex(r => new { r.CommitmentDeadlineUtc, r.Id })
                .HasFilter("[CommitmentFinalisedAtUtc] IS NULL AND [CommitmentDeadlineUtc] IS NOT NULL");
            request.HasOne(r => r.Group).WithOne().HasForeignKey<BulkPurchaseRequest>(r => r.GroupId).OnDelete(DeleteBehavior.Cascade);
            request.ToTable(table => table.HasCheckConstraint(
                "CK_BulkPurchaseRequests_Values",
                "[CombinedQuantity] >= 1 AND [MemberCount] >= 2 AND [Round] >= 1 AND ([TargetPrice] IS NULL OR [TargetPrice] > 0)"));
        });
        model.Entity<BulkPurchaseRequestTarget>(target =>
        {
            target.HasKey(t => new { t.RequestId, t.BusinessId, t.SellerRole });
            target.HasIndex(t => new { t.BusinessId, t.SellerRole, t.Status });
            target.Property(t => t.DeclineReason).HasMaxLength(SellerGroupOffer.DeclineReasonLimit);
            target.HasOne(t => t.Request).WithMany(r => r.Targets).HasForeignKey(t => t.RequestId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SellerGroupOffer>(offer =>
        {
            offer.Property(o => o.UnitPrice).HasPrecision(12, 2);
            offer.Property(o => o.DeliveryTimeline).HasMaxLength(SellerGroupOffer.DeliveryTimelineLimit);
            offer.Property(o => o.Notes).HasMaxLength(SellerGroupOffer.NotesLimit);
            offer.HasIndex(o => new { o.RequestId, o.BusinessId, o.SellerRole }).IsUnique();
            offer.HasIndex(o => o.GroupId);
            offer.HasOne(o => o.Request).WithMany(r => r.Offers).HasForeignKey(o => o.RequestId).OnDelete(DeleteBehavior.Cascade);
            offer.ToTable(table => table.HasCheckConstraint(
                "CK_SellerGroupOffers_Values",
                "[UnitPrice] > 0 AND [MinQuantity] >= 1 AND [MaxQuantity] >= [MinQuantity] AND [Revision] >= 1"));
        });
        model.Entity<BuyingGroupOfferVote>(vote =>
        {
            vote.HasKey(v => new { v.RequestId, v.MemberId });
            vote.HasIndex(v => v.MemberId);
            vote.HasOne(v => v.Request).WithMany(r => r.Votes).HasForeignKey(v => v.RequestId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<BuyingGroupCommitment>(commitment =>
        {
            commitment.HasKey(c => new { c.RequestId, c.MemberId });
            commitment.HasIndex(c => new { c.MemberId, c.Status });
            commitment.Property(c => c.UnitPrice).HasPrecision(12, 2);
            commitment.Property(c => c.TotalAmount).HasPrecision(12, 2);
            commitment.Property(c => c.RecipientName).HasMaxLength(BuyingGroupCommitment.NameLimit);
            commitment.Property(c => c.Phone).HasMaxLength(BuyingGroupCommitment.PhoneLimit);
            commitment.Property(c => c.AddressLine1).HasMaxLength(BuyingGroupCommitment.LineLimit);
            commitment.Property(c => c.AddressLine2).HasMaxLength(BuyingGroupCommitment.LineLimit);
            commitment.Property(c => c.Town).HasMaxLength(BuyingGroupCommitment.LineLimit);
            commitment.Property(c => c.County).HasMaxLength(32);
            commitment.Property(c => c.Postcode).HasMaxLength(BuyingGroupCommitment.PostcodeLimit);
            commitment.Property(c => c.PaymentInvoiceReference).HasMaxLength(BuyingGroupCommitment.ReferenceLimit);
            commitment.HasOne(c => c.Request).WithMany(r => r.Commitments).HasForeignKey(c => c.RequestId).OnDelete(DeleteBehavior.Cascade);
            commitment.ToTable(table => table.HasCheckConstraint(
                "CK_BuyingGroupCommitments_Values",
                "[Quantity] >= 1 AND [UnitPrice] > 0 AND [TotalAmount] >= 0"));
        });
        model.Entity<GroupOrder>(order =>
        {
            order.Property(o => o.UnitPrice).HasPrecision(12, 2);
            order.Property(o => o.TotalAmount).HasPrecision(12, 2);
            order.HasIndex(o => o.RequestId).IsUnique();
            order.HasIndex(o => new { o.BusinessId, o.SellerRole, o.Status });
            order.HasIndex(o => new { o.Status, o.DisputeWindowEndsOn, o.Id })
                .HasFilter($"[Status] = {(int)GroupOrderStatus.Delivered}");
            order.HasOne(o => o.Group).WithMany().HasForeignKey(o => o.GroupId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.Request).WithOne().HasForeignKey<GroupOrder>(o => o.RequestId).OnDelete(DeleteBehavior.Cascade);
            order.ToTable(table => table.HasCheckConstraint(
                "CK_GroupOrders_Values",
                "[TotalQuantity] >= 1 AND [UnitPrice] > 0 AND [TotalAmount] >= 0"));
        });
        model.Entity<GroupOrderManifest>(manifest =>
        {
            manifest.Property(m => m.TotalAmount).HasPrecision(12, 2);
            manifest.Property(m => m.RecipientName).HasMaxLength(BuyingGroupCommitment.NameLimit);
            manifest.Property(m => m.Phone).HasMaxLength(BuyingGroupCommitment.PhoneLimit);
            manifest.Property(m => m.AddressLine1).HasMaxLength(BuyingGroupCommitment.LineLimit);
            manifest.Property(m => m.AddressLine2).HasMaxLength(BuyingGroupCommitment.LineLimit);
            manifest.Property(m => m.Town).HasMaxLength(BuyingGroupCommitment.LineLimit);
            manifest.Property(m => m.County).HasMaxLength(32);
            manifest.Property(m => m.Postcode).HasMaxLength(BuyingGroupCommitment.PostcodeLimit);
            manifest.Property(m => m.PaymentInvoiceReference).HasMaxLength(BuyingGroupCommitment.ReferenceLimit);
            manifest.Property(m => m.TrackingReference).HasMaxLength(GroupOrder.TrackingLimit);
            manifest.Property(m => m.DisputeNotes).HasMaxLength(GroupOrderManifest.DisputeNotesLimit);
            manifest.HasIndex(m => new { m.GroupOrderId, m.MemberId }).IsUnique();
            manifest.HasIndex(m => m.MemberId);
            manifest.HasIndex(m => m.OrderId).HasFilter("[OrderId] IS NOT NULL");
            manifest.HasOne(m => m.GroupOrder).WithMany(o => o.Manifests).HasForeignKey(m => m.GroupOrderId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<DismissedGroupSuggestion>(dismissed =>
        {
            dismissed.HasKey(d => new { d.MemberId, d.GroupId });
            dismissed.HasOne(d => d.Group).WithMany().HasForeignKey(d => d.GroupId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<CategoryVisit>(visit =>
        {
            visit.HasKey(v => new { v.MemberId, v.Role, v.CategoryId });
            visit.Property(v => v.County).HasMaxLength(32);
            visit.HasIndex(v => new { v.Role, v.CategoryId, v.County });
            visit.HasOne<Category>().WithMany().HasForeignKey(v => v.CategoryId);
        });
        model.Entity<RestockRequest>(request =>
        {
            request.HasOne(r => r.Product).WithMany().HasForeignKey(r => r.ProductId);
            request.HasIndex(r => new { r.ProductId, r.MemberId }).IsUnique();
            request.HasIndex(r => r.MemberId);
            request.HasIndex(r => new { r.RequestedAtUtc, r.Id }).IncludeProperties(r => new { r.ProductId, r.MemberId });
        });
        model.Entity<ProductChange>(change =>
        {
            change.HasOne(c => c.Product).WithMany().HasForeignKey(c => c.ProductId);
            change.HasIndex(c => new { c.ProductId, c.AtUtc });
            change.HasIndex(c => c.MemberId);
        });
        model.Entity<DeliverySettings>(settings =>
        {
            settings.HasKey(s => s.BusinessId);
            settings.Property(s => s.Version).IsConcurrencyToken();
            settings.HasMany(s => s.Fees).WithOne().HasForeignKey(f => f.BusinessId);
        });
        model.Entity<DeliveryFee>(fee =>
        {
            fee.ToTable("DeliveryFees");
            fee.HasKey(f => new { f.BusinessId, f.County });
            fee.HasIndex(f => new { f.County, f.BusinessId });
            fee.Property(f => f.County).HasMaxLength(32);
            fee.Property(f => f.Amount).HasPrecision(12, 2);
        });
        model.Entity<PriceTier>(tier =>
        {
            tier.HasOne<Product>().WithMany(p => p.Tiers).HasForeignKey(t => t.ProductId);
            tier.Property(t => t.Price).HasPrecision(12, 2);
            tier.HasIndex(t => new { t.ProductId, t.Role, t.Quantity }).IsUnique().HasFilter(null);
        });
        model.Entity<ProductImage>(image =>
        {
            image.HasOne<Product>().WithMany(p => p.Images).HasForeignKey(i => i.ProductId);
            image.HasIndex(i => new { i.ProductId, i.Position });
        });
        model.Entity<Category>(category =>
        {
            category.HasOne<Category>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
            category.Property(c => c.Name).HasMaxLength(Category.NameLimit).UseCollation("Latin1_General_100_CI_AS");
            // Include roots (ParentId IS NULL) in sibling uniqueness.
            category.HasIndex(c => new { c.ParentId, c.Name }).IsUnique().HasFilter(null);
        });
        model.Entity<Product>(product =>
        {
            product.HasOne(p => p.Category).WithMany().HasForeignKey(p => p.CategoryId);
            product.Property(p => p.UnitPrice).HasPrecision(12, 2);
            product.Property(p => p.VatRate).HasPrecision(5, 2);
            product.Property(p => p.SalePrice).HasPrecision(12, 2);
            product.Property(p => p.Name).HasMaxLength(Product.NameLimit);
            product.Property(p => p.Brand).HasMaxLength(Product.BrandLimit);
            product.Property(p => p.Tags).HasMaxLength(Product.TagsLimit);
            product.Property(p => p.Highlights).HasMaxLength(Product.HighlightsLimit);
            product.Property(p => p.Specifications).HasMaxLength(Product.SpecificationsLimit);
            product.Property(p => p.Description).HasMaxLength(Product.DescriptionLimit);
            product.Property(p => p.Sku).HasMaxLength(Product.SkuLimit).UseCollation("Latin1_General_100_CI_AS");
            product.Property(p => p.Unit).HasMaxLength(Product.UnitLimit);
            product.HasIndex(p => new { p.BusinessId, p.Sku }).IsUnique();
            product.HasIndex(p => new { p.BusinessId, p.SellerRole, p.CreatedAtUtc });
            product.HasIndex(p => new { p.BusinessId, p.SellerRole, p.CategoryId, p.Name, p.Id })
                .HasFilter($"[State] = {(int)ProductState.Active} AND [UnitPrice] IS NOT NULL")
                .IncludeProperties(p => new
                {
                    p.Available, p.Reserved, p.AutoHide, p.LowStockThreshold, p.Unit, p.MinimumOrderQuantity,
                    p.PublishedAtUtc, p.UnitPrice, p.SalePrice, p.SaleFrom, p.SaleUntil, p.VatRate
                });
            product.Property(p => p.LowStockThreshold).HasDefaultValue(10);
            product.ToTable(table => table.HasCheckConstraint("CK_Products_Stock",
                "[Available] >= [Reserved] AND [Reserved] >= 0 AND [Incoming] >= 0 AND [LowStockThreshold] > 0"));
            product.Property(p => p.Version).IsRowVersion();
            product.ToTable(table => table.HasCheckConstraint("CK_Products_Minimum", "[MinimumOrderQuantity] >= 1"));
        });
    }
}

internal sealed class CategoryVisit
{
    public Guid MemberId { get; init; }
    public CommerceRole Role { get; init; }
    public Guid CategoryId { get; init; }
    public string? County { get; set; }
    public long Visits { get; set; }
}

internal sealed class Category
{
    public const int NameLimit = 80;
    public Guid Id { get; init; }
    public Guid? ParentId { get; init; }
    public required string Name { get; init; }
}

internal enum ProductState { Draft, Active, Paused }

internal sealed class Product
{
    public const int BrandLimit = 100, TagsLimit = 250, HighlightsLimit = 500, SpecificationsLimit = 4000;
    public const int NameLimit = 160, DescriptionLimit = 2000, SkuLimit = 64, UnitLimit = 40;
    public Guid Id { get; init; }
    public Guid BusinessId { get; init; }
    public CommerceRole SellerRole { get; init; }
    public required string Name { get; set; }
    public string? Brand { get; set; }
    public string? Tags { get; set; }
    public string? Highlights { get; set; }
    public string? Specifications { get; set; }
    public required string Description { get; set; }
    public required string Sku { get; set; }
    public required string Unit { get; set; }
    public int MinimumOrderQuantity { get; set; }

    /// <summary>Private customers can't change their mind about it, because the law exempts it. It may be made to order, for example.</summary>
    public bool IsFinalSale { get; set; }

    public Guid CategoryId { get; set; }
    public Category Category { get; set; } = null!;
    public ProductState State { get; set; } = ProductState.Draft;
    public bool PublishOnCompletion { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public int Available { get; set; }
    public int Reserved { get; set; }
    public int Incoming { get; set; }
    public int LowStockThreshold { get; set; } = 10;
    public bool AutoHide { get; set; }
    public DateTimeOffset? StockUpdatedAtUtc { get; set; }
    public int Sellable => Available - Reserved;
    public string StockStatus => Sellable == 0 ? "Out of stock" : Sellable <= LowStockThreshold ? "Low stock" : "In stock";
    public decimal? UnitPrice { get; set; }
    public decimal VatRate { get; set; }
    public decimal? SalePrice { get; set; }
    public DateOnly? SaleFrom { get; set; }
    public DateOnly? SaleUntil { get; set; }
    public List<PriceTier> Tiers { get; } = [];
    public List<ProductImage> Images { get; } = [];
    public byte[] Version { get; init; } = [];
}

internal sealed class ProductImage
{
    public const int Limit = 10;
    public Guid Id { get; init; }
    public Guid ProductId { get; init; }
    public int Position { get; set; }
    public required byte[] Content { get; init; }
}

internal sealed class PriceTier
{
    public Guid Id { get; init; }
    public Guid ProductId { get; init; }
    public CommerceRole? Role { get; init; }
    public int Quantity { get; init; }
    public decimal Price { get; set; }
}

internal sealed class DeliverySettings
{
    public Guid BusinessId { get; init; }
    public Guid Version { get; set; }
    public bool Collection { get; set; }
    public List<DeliveryFee> Fees { get; } = [];
}

internal sealed class DeliveryFee
{
    public Guid BusinessId { get; init; }
    public required string County { get; init; }
    public decimal Amount { get; set; }
}

internal sealed class RestockRequest
{
    public Guid Id { get; init; }
    public Guid MemberId { get; init; }
    public Guid ProductId { get; init; }
    public Product Product { get; init; } = null!;
    public DateTimeOffset RequestedAtUtc { get; init; }
}
