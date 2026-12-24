namespace CoopMarket.Data;

/// <summary>
///     The address that still has to hear that its account is deleted. The row goes once the email is sent.
/// </summary>
public sealed class DeletionNotice
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Email { get; init; }
    public required DateTime CreatedAtUtc { get; init; }

    /// <summary>When to send it, or to try again.</summary>
    public required DateTime DueAtUtc { get; set; }
}
