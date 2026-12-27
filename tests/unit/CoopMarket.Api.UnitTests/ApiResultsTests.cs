using CoopMarket.Api.Modules;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CoopMarket.Api.UnitTests;

public sealed class ApiResultsTests
{
    [Fact]
    public void Should_ReturnNoContent_When_IsDoneIsTrue()
    {
        IResult result = ApiResults.NoContentOrConflict(true);

        NoContent noContent = Assert.IsType<NoContent>(result);
        Assert.Equal(StatusCodes.Status204NoContent, noContent.StatusCode);
    }

    [Fact]
    public void Should_ReturnConflict_When_IsDoneIsFalse()
    {
        IResult result = ApiResults.NoContentOrConflict(false);

        Conflict conflict = Assert.IsType<Conflict>(result);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
    }
}
