namespace CoopMarket.Api.Modules.Members.Data;

/// <summary>A time during which a member can only bring running loans to an end. It lasts until an administrator reinstates them.</summary>
internal sealed class Suspension
{
    public const int TextMaxLength = 1000;

    /// <summary>Chosen by the caller, so that sending the same form twice makes one.</summary>
    public required Guid Id { get; init; }

    public required Guid MemberId { get; init; }

    /// <summary>Why, in the administrator's words. The member reads it.</summary>
    public required string Reason { get; init; }

    /// <summary>What only administrators read, or null.</summary>
    public string? PrivateNote { get; init; }

    /// <summary>The escalated case that led to it, or null.</summary>
    public Guid? CaseId { get; init; }

    /// <summary>The administrator's account.</summary>
    public required string StartedBy { get; init; }

    public required DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>The account of the administrator who reinstated the member. Null while it runs, or when the member left.</summary>
    public string? EndedBy { get; private set; }

    /// <summary>Null while the member is suspended.</summary>
    public DateTimeOffset? EndedAtUtc { get; private set; }

    /// <summary>
    ///     Whether listings, requests and cases still have to follow the start or the end. Saved with that change, so it
    ///     can't be forgotten.
    /// </summary>
    public bool MustApply { get; private set; } = true;

    /// <summary>Changes with every save, so that two administrators can't both end it.</summary>
    public byte[] Version { get; init; } = [];

    /// <summary>Reinstates the member.</summary>
    public void End(string accountId, DateTimeOffset now)
    {
        EndedBy = accountId;
        EndedAtUtc = now;
        MustApply = true;
    }
}
