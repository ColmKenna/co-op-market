namespace CoopMarket.Api.Modules.Catalogue.Data;

/// <summary>Stored by number, so never reuse a value.</summary>
internal enum ProductChangeKind
{
    Created = 0,
    DetailsChanged = 1,
    PricesChanged = 2,
    StockChanged = 3,
    ImagesChanged = 4,
    Published = 5,
    Paused = 6,
    ReturnedToDraft = 7
}

/// <summary>Who changed a product, because salespeople can do that for a wholesaler. It goes when the product does.</summary>
internal sealed class ProductChange
{
    public Guid Id { get; init; }
    public Guid ProductId { get; init; }
    public Product Product { get; init; } = null!;

    /// <summary>Null when they deleted their account.</summary>
    public Guid? MemberId { get; init; }

    public ProductChangeKind Kind { get; init; }
    public DateTimeOffset AtUtc { get; init; }
}
