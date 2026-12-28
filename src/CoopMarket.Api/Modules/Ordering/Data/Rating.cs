using System.Text.Json.Serialization;
using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.Modules.Ordering.Data;

/// <summary>What a rating is about. Stored by number, so never reuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RatingTopic>))]
internal enum RatingTopic
{
    /// <summary>Offered only to buyers.</summary>
    Goods = 0,

    Delivery = 1,
    Communication = 2,

    /// <summary>Offered only to sellers.</summary>
    Payment = 3
}

/// <summary>
///     What a buyer or a seller thinks of the other after an order. Others see the author's role and the month, and never
///     who it was or which order it is about. It has nothing to do with reviews from exchanges.
/// </summary>
internal sealed class Rating
{
    public const int Best = 5;
    public const int TextLimit = 500;

    /// <summary>How many days after an order completed it can be rated.</summary>
    public const int DaysToRate = 30;

    /// <summary>Chosen by the page, so that sending it twice rates once.</summary>
    public Guid Id { get; init; }

    public Guid OrderId { get; init; }

    /// <summary>Whether it is about the seller. Each side rates the other once for each order.</summary>
    public bool IsByBuyer { get; init; }

    /// <summary>Only for moderators and for the author's own data.</summary>
    public Guid AuthorId { get; init; }

    public Guid BusinessId { get; init; }
    public CommerceRole SellerRole { get; init; }
    public Guid BuyerId { get; init; }
    public CommerceRole BuyerRole { get; init; }

    /// <summary>The first day of the month in which the order completed.</summary>
    public DateOnly Month { get; init; }

    /// <summary>From 1 to <see cref="Best" />.</summary>
    public int Stars { get; init; }

    public string? Text { get; init; }
    public List<RatingTopic> Topics { get; init; } = [];
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>When a moderator removed it. The author still can't rate the order again.</summary>
    public DateTimeOffset? RemovedAtUtc { get; init; }

    public CommerceRole AuthorRole => IsByBuyer ? BuyerRole : SellerRole;
}
