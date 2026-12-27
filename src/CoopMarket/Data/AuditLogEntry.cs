using CoopMarket.Services.AuditLogs;

namespace CoopMarket.Data;

public class AuditLogEntry
{
    /// <summary>Replaces the name of someone who deleted their account. The table's trigger knows this text too.</summary>
    public const string DeletedAccount = "Deleted account";

    /// <summary>Fits SQL Server's 900-byte nonclustered index key limit (450 UTF-16 code units).</summary>
    public const int MaxTargetNameLength = 450;

    public static string? ClampTargetName(string? targetName) =>
        targetName is not null && targetName.Length > MaxTargetNameLength
            ? targetName[..MaxTargetNameLength]
            : targetName;

    public int Id { get; set; }

    public DateTime Timestamp { get; set; } // UTC

    public string CorrelationId { get; set; } = string.Empty;

    public string ActorSubjectId { get; set; } = string.Empty;

    public string ActorName { get; set; } = string.Empty;

    public string? IpAddress { get; set; }

    public string Category { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public AuditOutcome Outcome { get; set; }

    public string ReasonCode { get; set; } = string.Empty;

    public bool IsSuccess { get; set; }

    public string? TargetId { get; set; }

    public string? TargetName { get; set; }

    public string? OldValuesJson { get; set; }

    public string? NewValuesJson { get; set; }

    public string? Details { get; set; }
}