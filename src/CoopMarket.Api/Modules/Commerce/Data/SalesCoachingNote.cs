namespace CoopMarket.Api.Modules.Commerce.Data;

/// <summary>Private coaching note written by a Wholesaler Admin about an affiliated Salesperson. Never visible to the Salesperson.</summary>
internal sealed class SalesCoachingNote
{
    public const int NoteMaxLength = 2000;

    public Guid Id { get; init; }
    public Guid WholesalerBusinessId { get; init; }
    public Guid SalespersonMemberId { get; init; }
    public Guid AuthorMemberId { get; init; }
    public required string Note { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}
