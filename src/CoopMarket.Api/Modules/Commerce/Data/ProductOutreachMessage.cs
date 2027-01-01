namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Structured product outreach message sent by an affiliated Salesperson to a Retailer.</summary>
internal sealed class ProductOutreachMessage
{
    public const int ProductNameMaxLength = 150;
    public const int NoteMaxLength = 500;

    public Guid Id { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid RetailerBusinessId { get; init; }
    public Guid RetailerMemberId { get; init; }
    public Guid ProductId { get; init; }
    public required string ProductName { get; init; }
    public Guid? ImageId { get; init; }
    public decimal? RetailerUnitPrice { get; init; }
    public string? Note { get; init; }
    public DateTimeOffset SentAtUtc { get; init; }
}
