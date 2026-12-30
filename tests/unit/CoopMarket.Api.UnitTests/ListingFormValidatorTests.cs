using System.Text;
using CoopMarket.Api.Modules.Sharing;
using CoopMarket.Api.Modules.Sharing.Data;
using CoopMarket.Api.Photos;
using CoopMarket.Api.Places;
using CoopMarket.Api.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;

namespace CoopMarket.Api.UnitTests;

public sealed class ListingFormValidatorTests
{
    private static readonly PlaceDirectory Places = new();
    private static readonly byte[] ValidJpeg = CreateValidJpeg();

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly PhotoCleaner _cleaner = new();

    [Fact]
    public async Task Should_ReturnCheckedForm_When_ItemFormIsValid()
    {
        ListingForm form = CreateForm(
            title: "  Cordless drill  ",
            description: "  Works well with two batteries.  ",
            quantity: "ignored for items",
            useBy: "not-a-date",
            availabilityDescription: "ignored for items",
            place: "  cork  ",
            photos: CreatePhotoCollection(CreatePhotoFile("drill.jpg", ValidJpeg)));

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 0);

        Assert.Empty(errors);
        Assert.NotNull(details);
        Assert.Equal("Cordless drill", details.Title);
        Assert.Equal("Works well with two batteries.", details.Description);
        Assert.Null(details.Quantity);
        Assert.Null(details.UseBy);
        Assert.Null(details.AvailabilityDescription);
        Assert.Equal("Cork", details.Area.Name);
        Assert.Single(details.Photos);
        Assert.NotEmpty(details.Photos[0]);
    }

    [Fact]
    public async Task Should_ReturnCheckedForm_When_ProduceFormIsValid()
    {
        DateOnly today = Ireland.Today(_clock);
        ListingForm form = CreateForm(
            title: "Apples",
            description: "Freshly picked eating apples.",
            quantity: "  2 kg  ",
            useBy: today.AddDays(3).ToString("yyyy-MM-dd"),
            place: "Galway",
            photos: CreatePhotoCollection(CreatePhotoFile("apples.jpg", ValidJpeg)));

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Produce, keptPhotos: 0);

        Assert.Empty(errors);
        Assert.NotNull(details);
        Assert.Equal("2 kg", details.Quantity);
        Assert.Equal(today.AddDays(3), details.UseBy);
        Assert.Equal("Galway", details.Area.Name);
        Assert.Single(details.Photos);
    }

    [Fact]
    public async Task Should_AllowTimeOrSkillsWithoutPhotosAndIgnoreProduceFields()
    {
        string availability = new('a', Listing.AvailabilityDescriptionMaxLength);
        ListingForm form = CreateForm(quantity: "ignored", useBy: "not-a-date", availabilityDescription: $"  {availability}  ");

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.TimeOrSkills, keptPhotos: 0);

        Assert.Empty(errors);
        Assert.NotNull(details);
        Assert.Equal(availability, details.AvailabilityDescription);
        Assert.Null(details.Quantity);
        Assert.Null(details.UseBy);
        Assert.Empty(details.Photos);
    }

    [Fact]
    public async Task Should_RequireGeneralAvailabilityWithinTheLimitForTimeOrSkills()
    {
        foreach (string? availability in new[] { null, "   ", new string('a', Listing.AvailabilityDescriptionMaxLength + 1) })
        {
            ListingForm form = CreateForm(availabilityDescription: availability);
            (CheckedForm? details, Dictionary<string, string[]> errors) =
                await CheckAsync(form, ListingKind.TimeOrSkills, keptPhotos: 0);

            Assert.Null(details);
            Assert.Equal("availabilityDescription", Assert.Single(errors).Key);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnTitleError_When_TitleIsMissing(string? title)
    {
        ListingForm form = CreateForm(title: title, photos: CreatePhotoCollection());

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 1);

        Assert.Null(details);
        Assert.Equal([$"Enter a title of up to {Listing.TitleMaxLength} characters."], errors["title"]);
    }

    [Fact]
    public async Task Should_AcceptTitleAtMaxLengthAndRejectTitleOverMaxLength()
    {
        ListingForm atLimit = CreateForm(
            title: new string('a', Listing.TitleMaxLength),
            photos: CreatePhotoCollection());
        ListingForm overLimit = CreateForm(
            title: new string('a', Listing.TitleMaxLength + 1),
            photos: CreatePhotoCollection());

        (CheckedForm? validDetails, Dictionary<string, string[]> validErrors) =
            await CheckAsync(atLimit, ListingKind.Item, keptPhotos: 1);
        (CheckedForm? invalidDetails, Dictionary<string, string[]> invalidErrors) =
            await CheckAsync(overLimit, ListingKind.Item, keptPhotos: 1);

        Assert.Empty(validErrors);
        Assert.NotNull(validDetails);
        Assert.Null(invalidDetails);
        Assert.Equal([$"Enter a title of up to {Listing.TitleMaxLength} characters."], invalidErrors["title"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnDescriptionError_When_DescriptionIsMissing(string? description)
    {
        ListingForm form = CreateForm(description: description, photos: CreatePhotoCollection());

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 1);

        Assert.Null(details);
        Assert.Equal([$"Enter a description of up to {Listing.DescriptionMaxLength} characters."], errors["description"]);
    }

    [Fact]
    public async Task Should_AcceptDescriptionAtMaxLengthAndRejectDescriptionOverMaxLength()
    {
        ListingForm atLimit = CreateForm(
            description: new string('d', Listing.DescriptionMaxLength),
            photos: CreatePhotoCollection());
        ListingForm overLimit = CreateForm(
            description: new string('d', Listing.DescriptionMaxLength + 1),
            photos: CreatePhotoCollection());

        (CheckedForm? validDetails, Dictionary<string, string[]> validErrors) =
            await CheckAsync(atLimit, ListingKind.Item, keptPhotos: 1);
        (CheckedForm? invalidDetails, Dictionary<string, string[]> invalidErrors) =
            await CheckAsync(overLimit, ListingKind.Item, keptPhotos: 1);

        Assert.Empty(validErrors);
        Assert.NotNull(validDetails);
        Assert.Null(invalidDetails);
        Assert.Equal([$"Enter a description of up to {Listing.DescriptionMaxLength} characters."], invalidErrors["description"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Atlantis")]
    public async Task Should_ReturnPlaceError_When_PlaceIsUnknown(string? place)
    {
        ListingForm form = CreateForm(place: place, photos: CreatePhotoCollection());

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 1);

        Assert.Null(details);
        Assert.Equal([PlacesEndpoints.Unknown], errors["place"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnQuantityError_When_ProduceQuantityIsMissing(string? quantity)
    {
        ListingForm form = CreateForm(
            quantity: quantity,
            useBy: Ireland.Today(_clock).ToString("yyyy-MM-dd"),
            photos: CreatePhotoCollection());

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Produce, keptPhotos: 1);

        Assert.Null(details);
        Assert.Equal([$"Say how much there is, in up to {Listing.QuantityMaxLength} characters."], errors["quantity"]);
    }

    [Fact]
    public async Task Should_AcceptProduceQuantityAtMaxLengthAndRejectOverMaxLength()
    {
        string today = Ireland.Today(_clock).ToString("yyyy-MM-dd");
        ListingForm atLimit = CreateForm(
            quantity: new string('q', Listing.QuantityMaxLength),
            useBy: today,
            photos: CreatePhotoCollection());
        ListingForm overLimit = CreateForm(
            quantity: new string('q', Listing.QuantityMaxLength + 1),
            useBy: today,
            photos: CreatePhotoCollection());

        (CheckedForm? validDetails, Dictionary<string, string[]> validErrors) =
            await CheckAsync(atLimit, ListingKind.Produce, keptPhotos: 1);
        (CheckedForm? invalidDetails, Dictionary<string, string[]> invalidErrors) =
            await CheckAsync(overLimit, ListingKind.Produce, keptPhotos: 1);

        Assert.Empty(validErrors);
        Assert.NotNull(validDetails);
        Assert.Null(invalidDetails);
        Assert.Equal([$"Say how much there is, in up to {Listing.QuantityMaxLength} characters."], invalidErrors["quantity"]);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("not-a-date", false)]
    [InlineData("2026-06-14", false)]
    [InlineData("2026-06-15", true)]
    [InlineData("2027-06-15", true)]
    [InlineData("2027-06-16", false)]
    public async Task Should_ValidateProduceUseByBounds(string? useBy, bool expectedValid)
    {
        ListingForm form = CreateForm(
            quantity: "1 basket",
            useBy: useBy,
            photos: CreatePhotoCollection());

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Produce, keptPhotos: 1);

        if (expectedValid)
        {
            Assert.Empty(errors);
            Assert.NotNull(details);
            Assert.Equal(DateOnly.Parse(useBy!), details.UseBy);
        }
        else
        {
            Assert.Null(details);
            Assert.Equal([DateRangeParser.WithinOneYearError], errors["useBy"]);
        }
    }

    [Fact]
    public async Task Should_ReturnPhotosError_When_TotalPhotoCountIsZeroOrExceedsMaximum()
    {
        ListingForm noPhotos = CreateForm(photos: CreatePhotoCollection());
        ListingForm tooManyPhotos = CreateForm(photos: CreatePhotoCollection(
            CreatePhotoFile("1.jpg", ValidJpeg),
            CreatePhotoFile("2.jpg", ValidJpeg)));

        (CheckedForm? zeroDetails, Dictionary<string, string[]> zeroErrors) =
            await CheckAsync(noPhotos, ListingKind.Item, keptPhotos: 0);
        (CheckedForm? excessDetails, Dictionary<string, string[]> excessErrors) =
            await CheckAsync(tooManyPhotos, ListingKind.Item, keptPhotos: Listing.MaxPhotos - 1);

        Assert.Null(zeroDetails);
        Assert.Equal([$"Have 1 to {Listing.MaxPhotos} photos."], zeroErrors["photos"]);
        Assert.Null(excessDetails);
        Assert.Equal([$"Have 1 to {Listing.MaxPhotos} photos."], excessErrors["photos"]);
    }

    [Fact]
    public async Task Should_AcceptExactlyMaxPhotosAcrossKeptAndUploaded()
    {
        ListingForm form = CreateForm(photos: CreatePhotoCollection(
            CreatePhotoFile("1.jpg", ValidJpeg),
            CreatePhotoFile("2.jpg", ValidJpeg)));

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: Listing.MaxPhotos - 2);

        Assert.Empty(errors);
        Assert.NotNull(details);
        Assert.Equal(2, details.Photos.Count);
    }

    [Fact]
    public async Task Should_ReturnPhotosError_When_UploadExceedsMaxUploadBytes()
    {
        var oversized = new FormFile(Stream.Null, 0, PhotoCleaner.MaxUploadBytes + 1, "photos", "huge.jpg");
        ListingForm form = CreateForm(photos: CreatePhotoCollection(oversized));

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 0);

        Assert.Null(details);
        Assert.Equal([$"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB."], errors["photos"]);
    }

    [Fact]
    public async Task Should_ReturnNotAPhotoError_When_PhotoCleaningRejectsUpload()
    {
        IFormFile notAPhoto = CreatePhotoFile("fake.jpg", Encoding.UTF8.GetBytes("not an image"));
        ListingForm form = CreateForm(photos: CreatePhotoCollection(notAPhoto));

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 0);

        Assert.Null(details);
        Assert.Equal([PhotoCleaner.NotAPhoto], errors["photos"]);
    }

    [Fact]
    public async Task Should_SkipPhotoCleaning_When_FormFieldsHaveErrors()
    {
        int cleanerCalls = 0;
        var trackingCleaner = new PhotoCleaner(1, data =>
        {
            Interlocked.Increment(ref cleanerCalls);
            return data.ToArray();
        });
        ListingForm form = CreateForm(
            title: "",
            photos: CreatePhotoCollection(CreatePhotoFile("fake.jpg", Encoding.UTF8.GetBytes("not an image"))));

        (CheckedForm? details, Dictionary<string, string[]> errors) =
            await CheckAsync(form, ListingKind.Item, keptPhotos: 0, cleaner: trackingCleaner);

        Assert.Null(details);
        Assert.True(errors.ContainsKey("title"));
        Assert.False(errors.ContainsKey("photos"));
        Assert.Equal(0, cleanerCalls);
    }

    private Task<(CheckedForm? Details, Dictionary<string, string[]> Errors)> CheckAsync(
        ListingForm form, ListingKind kind, int keptPhotos, PhotoCleaner? cleaner = null) =>
        ListingFormValidator.CheckAsync(
            form, kind, keptPhotos, Ireland.Today(_clock), Places, cleaner ?? _cleaner, CancellationToken.None);

    private static ListingForm CreateForm(
        string? title = "Garden fork",
        string? description = "Sturdy stainless steel fork.",
        string? quantity = null,
        string? useBy = null,
        string? availabilityDescription = null,
        string? place = "Cork",
        IFormFileCollection? photos = null) =>
        new(title, description, quantity, useBy, availabilityDescription, place, photos ?? CreatePhotoCollection());

    private static FormFileCollection CreatePhotoCollection(params IFormFile[] files)
    {
        var collection = new FormFileCollection();
        foreach (IFormFile file in files)
            collection.Add(file);
        return collection;
    }

    private static IFormFile CreatePhotoFile(string fileName, byte[] content) =>
        new FormFile(new MemoryStream(content), 0, content.Length, "photos", fileName);

    private static byte[] CreateValidJpeg()
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(20, 20));
        surface.Canvas.Clear(SKColors.ForestGreen);
        using SKImage image = surface.Snapshot();
        using SKData data = image.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }
}
