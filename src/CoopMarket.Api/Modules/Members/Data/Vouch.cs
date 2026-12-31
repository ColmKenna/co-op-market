namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>A verified member's or Community Champion's word that another one can be trusted. Withdrawing an ordinary vouch deletes it; suspending the subject withdraws a Champion vouch permanently.</summary>
internal sealed class Vouch
{
    public required Guid AuthorId { get; init; }

    /// <summary>The member they vouch for.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>Whether this vouch was issued by a Community Champion for a newcomer with no completed exchanges.</summary>
    public bool IsChampion { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>When a Champion vouch was automatically withdrawn because the subject was suspended.</summary>
    public DateTimeOffset? WithdrawnAtUtc { get; set; }
}
