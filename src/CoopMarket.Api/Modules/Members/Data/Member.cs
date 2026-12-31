using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>What other members can see about a person. Full names and email addresses stay on the sign-in server.</summary>
internal sealed class Member
{
    public const int DisplayNameMaxLength = 50;

    /// <summary>The ID used in links. It differs from the account ID, which other members never see.</summary>
    public Guid Id { get; init; }

    /// <summary>The account's <c>sub</c> on the sign-in server.</summary>
    public required string AccountId { get; init; }

    public required string DisplayName { get; init; }
    public required DateTimeOffset JoinedAtUtc { get; init; }

    /// <summary>Null until the member chooses one.</summary>
    public Area? Area { get; set; }

    /// <summary>Whether the site has asked for one next to another member's details. It asks only once.</summary>
    public bool WasAskedForArea { get; init; }

    /// <summary>Whether an administrator designated this member as a Community Champion (US-042).</summary>
    public bool IsCommunityChampion { get; set; }
}
