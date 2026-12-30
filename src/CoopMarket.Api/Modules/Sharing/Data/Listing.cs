using CoopMarket.Api.Photos;
using System.Text.Json.Serialization;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Sharing.Data;

/// <summary>What a listing offers. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListingKind>))]
public enum ListingKind
{
    /// <summary>Something to lend, which comes back.</summary>
    Item = 0,

    /// <summary>Surplus food to give away.</summary>
    Produce = 1,

    /// <summary>Help a member offers in their own time.</summary>
    TimeOrSkills = 2
}

/// <summary>Something a member offers to others.</summary>
internal sealed class Listing
{
    public const int TitleMaxLength = 100;
    public const int DescriptionMaxLength = 2000;
    public const int QuantityMaxLength = 50;
    public const int AvailabilityDescriptionMaxLength = 200;
    public const int MaxPhotos = 5;

    /// <summary>Chosen by the caller, so that sending the same listing twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid MemberId { get; init; }
    public ListingKind Kind { get; init; }
    public required string Title { get; set; }
    public required string Description { get; set; }

    /// <summary>How much produce there is, in the member's words, such as "2 kg". Null for an item.</summary>
    public string? Quantity { get; set; }

    /// <summary>The last day the produce is good, in Ireland. Null for an item.</summary>
    public DateOnly? UseBy { get; set; }

    /// <summary>When the member can help, in their own words. Only for time or skills.</summary>
    public string? AvailabilityDescription { get; set; }

    /// <summary>Roughly where to collect something or find help.</summary>
    public required Area Area { get; set; }

    /// <summary>What the member chose. The listing is offered only while it isn't promised as well.</summary>
    public bool IsAvailable { get; set; } = true;

    /// <summary>The exchange whose members agreed on it, or null when it isn't promised to anyone.</summary>
    public Guid? PromisedTo { get; init; }

    /// <summary>Whether that exchange's members confirmed that it changed hands.</summary>
    public bool IsOnLoan { get; init; }

    /// <summary>Whether its owner is suspended. Kept apart from <see cref="IsAvailable" />, so that reinstating them brings back what was there.</summary>
    public bool IsHidden { get; init; }

    public required DateTimeOffset PublishedAtUtc { get; init; }
    public List<ListingPhoto> Photos { get; init; } = [];
}

/// <summary>A photo, already made safe by <see cref="PhotoCleaner" />.</summary>
internal sealed class ListingPhoto
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ListingId { get; init; }

    /// <summary>The first photo has the lowest position and stands for the listing.</summary>
    public required int Position { get; init; }

    /// <summary>A JPEG file.</summary>
    public required byte[] Content { get; init; }
}
