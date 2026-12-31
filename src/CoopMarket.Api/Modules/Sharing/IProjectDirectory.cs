namespace CoopMarket.Api.Modules.Sharing;

/// <summary>What other modules may do with a member's community projects.</summary>
internal interface IProjectDirectory
{
    /// <summary>Hides every project a member organises while they are suspended or paused, or restores them. Safe to repeat.</summary>
    Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken);

    /// <summary>Releases a departing member's commitments and hides or deletes their projects. Safe to repeat.</summary>
    Task EraseAsync(Guid memberId, CancellationToken cancellationToken);
}
