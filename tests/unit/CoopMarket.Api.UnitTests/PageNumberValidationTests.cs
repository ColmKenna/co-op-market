using CoopMarket.Api.Pagination;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CoopMarket.Api.UnitTests;

public sealed class PageNumberValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(1000)]
    public void Should_ReturnNull_When_PageIsNullOrWithinRange(int? page)
    {
        IResult? result = PageNumberValidation.Validate(page);

        Assert.Null(result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void Should_ReturnValidationProblem_When_PageIsOutOfRange(int page)
    {
        IResult? result = PageNumberValidation.Validate(page);

        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal(["page"], details.Errors.Keys);
        Assert.Equal(["Choose a page from 1 to 1000."], Assert.Contains("page", details.Errors));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(1000)]
    public void Should_LeaveErrorsUnchanged_When_PageIsNullOrWithinRange(int? page)
    {
        var errors = new Dictionary<string, string[]>
        {
            ["place"] = ["Unknown place."]
        };

        PageNumberValidation.AddErrorIfInvalid(page, errors);

        Assert.Single(errors);
        Assert.Equal(["Unknown place."], Assert.Contains("place", errors));
        Assert.DoesNotContain("page", errors);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void Should_AddPageErrorAndPreserveExistingErrors_When_PageIsOutOfRange(int page)
    {
        var errors = new Dictionary<string, string[]>
        {
            ["place"] = ["Unknown place."]
        };

        PageNumberValidation.AddErrorIfInvalid(page, errors);

        Assert.Equal(2, errors.Count);
        Assert.Equal(["Unknown place."], Assert.Contains("place", errors));
        Assert.Equal(["Choose a page from 1 to 1000."], Assert.Contains("page", errors));
    }
}
