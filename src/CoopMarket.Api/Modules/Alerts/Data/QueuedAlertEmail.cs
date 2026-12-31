namespace CoopMarket.Api.Modules.Alerts.Data;

/// <summary>
///     An alert waiting to be emailed. Never stores an email address — the dispatcher asks the sign-in server for the
///     member's current address right before sending.
/// </summary>
internal sealed class QueuedAlertEmail
{
    public required Guid Id { get; init; }
    public required Guid AlertId { get; init; }
    public required Guid MemberId { get; init; }
    public required AlertKind Kind { get; init; }
    public required Guid SubjectId { get; init; }
    public required string Title { get; init; }
    public Guid? ActorId { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset DueAtUtc { get; init; }
    public int Attempts { get; init; }
}
