using System.Text.Json.Serialization;

namespace CoopMarket.Web.Services;

/// <param name="Represents">The wholesaler's name when a salesperson asks. Null for sellers themselves.</param>
public sealed record SellerCatalogueDto(
    bool Complete, SellerProductDto[] Products, CategoryDto[] Categories, string? Represents = null)
{
    public bool HasMore { get; init; }
}

/// <param name="By">Null when they deleted their account.</param>
public sealed record ProductChangeDto(ProductChangeKind Kind, string? By, DateTimeOffset AtUtc);

[JsonConverter(typeof(JsonStringEnumConverter<ProductChangeKind>))]
public enum ProductChangeKind
{
    Created,
    DetailsChanged,
    PricesChanged,
    StockChanged,
    ImagesChanged,
    Published,
    Paused,
    ReturnedToDraft
}

public sealed record SellerProductDto(Guid Id, string Name, string Sku, string Unit, int MinimumOrderQuantity,
    Guid CategoryId, string State, bool PublishOnCompletion, string? Description, string? Version, Guid[] ImageIds, int Sellable, string StockStatus,
    string? Brand = null, string? Tags = null, string? Highlights = null, string? Specifications = null,
    bool IsFinalSale = false);
public sealed record CategoryDto(Guid Id, string Path, string? Name = null, Guid? ParentId = null, int Count = 0, int PopularityRank = 0);
public sealed record ProductCreatedDto(Guid Id);
public sealed record DraftInput(string? Name, string? Sku, string? Description, string? Unit, int MinimumOrderQuantity,
    Guid? CategoryId, string? NewCategory, bool PublishOnCompletion, string? Version = null,
    string? Brand = null, string? Tags = null, string? Highlights = null, string? Specifications = null,
    bool IsFinalSale = false);

public sealed record PriceRowDto(CommerceRole? Role, int Quantity, decimal Price);
public sealed record PriceChangeDto(string Version, decimal UnitPrice, decimal VatRate, decimal? SalePrice,
    DateOnly? SaleFrom, DateOnly? SaleUntil, PriceRowDto[] Tiers);
public sealed record UnitBreakDto(int Quantity, decimal UnitPrice);
public sealed record BuyerPriceDto(decimal UnitPrice, bool Sale, string VatLabel, UnitBreakDto[] Tiers);
public sealed record PricePreviewDto(CommerceRole Role, BuyerPriceDto Price);
public sealed record SellerPricingDto(string Name, string Version, CommerceRole SellerRole, int MinimumOrderQuantity,
    decimal? UnitPrice, bool NoVat, decimal VatRate, decimal? SalePrice, DateOnly? SaleFrom, DateOnly? SaleUntil,
    PriceRowDto[] Tiers, PricePreviewDto[]? Preview, Guid? RepresentedBusinessId = null);

public sealed record InventoryDto(string Name, string Sku, string Unit, string Version, string StockStatus,
    int Available, int Reserved, int Incoming, int Sellable, int LowStockThreshold, bool AutoHide, DateTimeOffset? StockUpdatedAtUtc,
    Guid? RepresentedBusinessId = null);
public sealed record StockInput(string Version, int Available, int LowStockThreshold, bool AutoHide);

public sealed record DeliveryDto(Guid Version, bool Collection, Dictionary<string, decimal?> Fees);

public sealed record SearchCardDto(Guid Id, string Name, Guid ImageId, string Seller, CommerceRole SellerRole,
    decimal? Rating, decimal UnitPrice, string VatLabel, bool Sale, string Unit, int MinimumOrderQuantity, string StockStatus);
public sealed record SellerFilterDto(Guid Id, string Name, bool Previous);
public sealed record SearchPageDto(SearchCardDto[] Products, int Total, bool HasMore, string[] Counties, CategoryDto[] Categories,
    SellerFilterDto[]? Sellers = null);

public sealed record SellerDto(Guid Id, CommerceRole Role, string Name, string ContactEmail, bool IsNotVatRegistered,
    string? VatNumber, string AddressLine1, string? AddressLine2, string Place, string? Postcode, DateTimeOffset JoinedAtUtc,
    string? Phone = null);
/// <param name="Rating">What buyers think of the seller, or null when nobody rated them yet.</param>
public sealed record SellerProfileDto(
    SellerDto Business, bool Collection, Dictionary<string, decimal> Fees, RatingSummaryDto? Rating = null)
{
    public RatingPageDto? Reviews { get; init; }
}

public sealed record ProductDetailsDto(Guid Id, string Name, string Description, string? Brand, string? Highlights,
    string? Specifications, string Unit, int MinimumOrderQuantity, string StockStatus, Guid[] Images,
    int Quantity, BuyerPriceDto Price, SellerProfileDto Seller, CategoryDto[] Breadcrumbs, bool Subscribed, bool IsYours = false,
    bool IsFinalSale = false);
public sealed record RestockDto(Guid ProductId, string? Name, DateTimeOffset RequestedAtUtc);

/// <param name="Products">The lowest stock first. There can be more.</param>
public sealed record LowStockDto(int Count, LowStockProductDto[] Products);

public sealed record LowStockProductDto(Guid Id, string Name, int Sellable, int LowStockThreshold);
