namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>A verified member's word that another one can be trusted. Withdrawing it deletes it.</summary>
internal sealed class Vouch
{
    public required Guid AuthorId { get; init; }

    /// <summary>The member they vouch for.</summary>
    public required Guid SubjectId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }
}
