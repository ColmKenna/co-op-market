using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CoopMarket.Api.UnitTests;

public sealed class PhotoUploadValidationTests
{
    [Theory]
    [InlineData(1, 11L * 1024 * 1024)]
    [InlineData(3, 31L * 1024 * 1024)]
    [InlineData(6, 61L * 1024 * 1024)]
    public void Should_ComputeMaxRequestBytesWithFormOverhead_When_GivenMaxPhotos(int maxPhotos, long expectedBytes)
    {
        long actual = PhotoUploadValidation.MaxRequestBytes(maxPhotos);

        Assert.Equal(expectedBytes, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Should_ThrowArgumentOutOfRangeException_When_MaxPhotosIsNotPositive(int maxPhotos) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PhotoUploadValidation.MaxRequestBytes(maxPhotos));

    [Fact]
    public void Should_LeaveErrorsEmpty_When_AllPhotosAreWithinSizeLimit()
    {
        var photos = new FormFileCollection
        {
            new FormFile(Stream.Null, 0, PhotoCleaner.MaxUploadBytes, "photos", "exact-limit.jpg")
        };
        var errors = new Dictionary<string, string[]>();

        PhotoUploadValidation.AddSizeErrorIfTooLarge(photos, errors);

        Assert.Empty(errors);
    }

    [Fact]
    public void Should_AddPhotosSizeError_When_AnyPhotoExceedsSizeLimit()
    {
        var photos = new FormFileCollection
        {
            new FormFile(Stream.Null, 0, 1024, "photos", "small.jpg"),
            new FormFile(Stream.Null, 0, PhotoCleaner.MaxUploadBytes + 1, "photos", "too-large.jpg")
        };
        var errors = new Dictionary<string, string[]>();

        PhotoUploadValidation.AddSizeErrorIfTooLarge(photos, errors);

        Assert.Equal(["Each photo can be up to 10 MB."], Assert.Contains("photos", errors));
    }

    [Fact]
    public void Should_AddNotAPhotoError_When_Requested()
    {
        var errors = new Dictionary<string, string[]>();

        PhotoUploadValidation.AddNotAPhotoError(errors);

        Assert.Equal([PhotoCleaner.NotAPhoto], Assert.Contains("photos", errors));
    }

    [Fact]
    public void Should_ReturnValidationProblemWithNotAPhotoMessage_When_NotAPhotoProblemCalled()
    {
        IResult result = PhotoUploadValidation.NotAPhotoProblem();

        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        HttpValidationProblemDetails details = Assert.IsType<HttpValidationProblemDetails>(problem.ProblemDetails);
        Assert.Equal(["photos"], details.Errors.Keys);
        Assert.Equal([PhotoCleaner.NotAPhoto], Assert.Contains("photos", details.Errors));
    }
}
