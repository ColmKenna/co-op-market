namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>What one member of a completed exchange thinks of the other. Everyone signed in can read it.</summary>
internal sealed class Review
{
    public const int CommentMaxLength = 1000;
    public const int BestRating = 5;

    public required Guid ExchangeId { get; init; }

    /// <summary>Who wrote it. Each member writes one for an exchange, and can change it.</summary>
    public required Guid AuthorId { get; init; }

    /// <summary>Who it is about.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>From 1 to <see cref="BestRating" />.</summary>
    public required int Rating { get; set; }

    public required string Comment { get; set; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? EditedAtUtc { get; set; }
}
