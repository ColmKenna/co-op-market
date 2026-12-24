namespace CoopMarket.Data;

/// <summary>Something a person agreed to or stated when they registered. Rows are added and never changed.</summary>
public sealed class ConsentRecord
{
    public long Id { get; init; }
    public required string UserId { get; init; }
    public required ConsentKind Kind { get; init; }

    /// <summary>The <see cref="Configuration.PrivacyNotice.Version" /> that was shown, or null for a statement.</summary>
    public string? NoticeVersion { get; init; }

    public required DateTimeOffset GivenAtUtc { get; init; }
}

/// <summary>Stored by name, so a value must not be renamed.</summary>
public enum ConsentKind
{
    PrivacyNotice,
    AgeOver18
}
