using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class SalesPipelineRulesTests
{
    [Theory]
    [InlineData("Prospecting", 29, false)]
    [InlineData("Prospecting", 30, true)]
    [InlineData("Contacted", 45, true)]
    [InlineData("MeetingScheduled", 31, true)]
    [InlineData("MeetingHeld", 31, true)]
    [InlineData("ProposalSent", 31, true)]
    [InlineData("OrderPlaced", 60, false)]
    [InlineData("ClosedLost", 60, false)]
    public void Should_FlagGoneCold_AfterThirtyDays_ExceptTerminalStages(
        string stageName, int daysAgo, bool expected)
    {
        OpportunityStage stage = Enum.Parse<OpportunityStage>(stageName);
        DateTimeOffset now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset lastActivity = now.AddDays(-daysAgo);

        Assert.Equal(expected, SalesPipeline.ComputeIsGoneCold(stage, lastActivity, now));
    }
}
