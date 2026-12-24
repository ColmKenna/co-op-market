namespace CoopMarket.Web.Sessions.Data;

/// <summary>A session, or all of one account's sessions until a moment, that the website must refuse.</summary>
internal sealed class EndedSession
{
    /// <summary>Made by <see cref="EndedSessions" /> from a session's or an account's ID.</summary>
    public required string Key { get; init; }

    public required DateTimeOffset EndedAtUtc { get; set; }
}
