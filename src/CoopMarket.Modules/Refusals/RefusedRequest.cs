namespace CoopMarket.Modules.Refusals;

/// <summary>
///     A request someone signed in made without permission. The database never lets one be changed or deleted, so
///     it must not hold a name, an email address, an IP address or anything the person typed.
/// </summary>
public sealed class RefusedRequest
{
    public long Id { get; private init; }

    public required DateTimeOffset RefusedAtUtc { get; init; }

    /// <summary>The account's ID, or the application's when it asked for itself.</summary>
    public required string AccountId { get; init; }

    /// <summary>The application that refused, such as <c>CoopMarket.Api</c>.</summary>
    public required string Site { get; init; }

    public required string Method { get; init; }

    /// <summary>Without the query, which can hold personal details.</summary>
    public required string Address { get; init; }

    /// <summary>The trace ID, which the ordinary logs of every site involved also carry.</summary>
    public required string TraceId { get; init; }
}
