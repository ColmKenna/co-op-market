using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class MemberDepartureTests
{
    [Fact]
    public void Should_KeepPauseDurationAt90DaysAndWarningLeadTimeAt14Days()
    {
        Assert.Equal(TimeSpan.FromDays(90), Departures.PauseDuration);
        Assert.Equal(TimeSpan.FromDays(14), Departures.WarningLeadTime);
    }

    [Fact]
    public void Should_RecordEndMetadataAndRequireReapply_When_SuspensionEnds()
    {
        DateTimeOffset startedAt = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset endedAt = new(2026, 6, 10, 15, 30, 0, TimeSpan.Zero);
        Suspension suspension = new()
        {
            Id = Guid.NewGuid(),
            MemberId = Guid.NewGuid(),
            Reason = "Policy violation",
            StartedBy = "admin-1",
            StartedAtUtc = startedAt
        };

        suspension.End("admin-2", endedAt);

        Assert.Equal("admin-2", suspension.EndedBy);
        Assert.Equal(endedAt, suspension.EndedAtUtc);
        Assert.True(suspension.MustApply);
    }
}
