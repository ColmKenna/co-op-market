using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Exchanges.Data;

/// <summary>How something gets from its owner to whoever asked for it. The numbers are stored, so don't change them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HandoverMethod>))]
public enum HandoverMethod
{
    /// <summary>Whoever asked for it collects it from its owner.</summary>
    Collect = 0,

    /// <summary>The owner brings it.</summary>
    Deliver = 1,

    /// <summary>They meet somewhere else.</summary>
    Meet = 2
}

/// <summary>How, when and where something is handed over. A change makes a new plan.</summary>
internal sealed class HandoverPlan
{
    public const int PlaceMaxLength = 200;

    /// <summary>Chosen by the caller, so that sending the same form twice makes one plan.</summary>
    public required Guid Id { get; init; }

    /// <summary>Who suggested it.</summary>
    public required Guid AuthorId { get; init; }

    public required HandoverMethod Method { get; init; }

    /// <summary>The day in Ireland.</summary>
    public required DateOnly Day { get; init; }

    /// <summary>The time in Ireland.</summary>
    public required TimeOnly Time { get; init; }

    /// <summary>Often someone's address, so it is deleted when either member leaves.</summary>
    public required string Place { get; init; }

    /// <summary>Whether the other member accepted it.</summary>
    public bool IsAgreed { get; set; }
}
