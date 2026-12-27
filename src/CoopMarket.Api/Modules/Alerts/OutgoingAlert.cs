using CoopMarket.Api.Modules.Alerts.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Alerts;

/// <summary>
///     An alert waiting in the schema of the module that sends it. It is saved together with the change it reports, so
///     neither can happen without the other, and <see cref="AlertSender{TContext}" /> then delivers it.
/// </summary>
internal sealed class OutgoingAlert
{
    public const int DefaultTitleLimit = 100;

    /// <summary>Numbered by the database, which keeps the order.</summary>
    public long Id { get; init; }

    public Guid AlertId { get; init; } = Guid.NewGuid();
    public required Guid MemberId { get; init; }

    /// <summary>Null to say nothing new, and only settle what was urgent about the subject.</summary>
    public required AlertKind? Kind { get; init; }

    public required Guid SubjectId { get; init; }
    public required string Title { get; init; }
    public Guid? ActorId { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
}

internal static class OutgoingAlertModel
{
    /// <summary>Adds the table to the sending module's own schema.</summary>
    public static void AddOutgoingAlerts(this ModelBuilder modelBuilder, int titleLimit = OutgoingAlert.DefaultTitleLimit) =>
        modelBuilder.Entity<OutgoingAlert>(alert =>
        {
            alert.ToTable("OutgoingAlerts");
            alert.Property(x => x.Title).HasMaxLength(titleLimit);
        });
}
