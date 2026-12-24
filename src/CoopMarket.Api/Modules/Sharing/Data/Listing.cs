using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Sharing.Data;

/// <summary>An item a member offers to lend.</summary>
internal sealed class Listing
{
    public const int TitleMaxLength = 100;
    public const int DescriptionMaxLength = 2000;
    public const int MaxPhotos = 5;

    /// <summary>Chosen by the caller, so that sending the same listing twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid MemberId { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }

    /// <summary>Roughly where to collect it.</summary>
    public required Area Area { get; init; }

    public bool IsAvailable { get; set; } = true;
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
