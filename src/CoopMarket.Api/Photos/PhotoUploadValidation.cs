namespace CoopMarket.Api.Photos;

internal static class PhotoUploadValidation
{
    public const string FieldName = "photos";

    private const long FormOverheadBytes = 1024 * 1024;
    private static readonly string MaxUploadSizeError =
        $"Each photo can be up to {PhotoCleaner.MaxUploadBytes / 1024 / 1024} MB.";

    public static long MaxRequestBytes(int maxPhotos)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPhotos);
        return (maxPhotos * (long)PhotoCleaner.MaxUploadBytes) + FormOverheadBytes;
    }

    public static void AddSizeErrorIfTooLarge(IFormFileCollection photos, IDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(photos);
        ArgumentNullException.ThrowIfNull(errors);

        if (photos.Any(photo => photo.Length > PhotoCleaner.MaxUploadBytes))
            errors[FieldName] = [MaxUploadSizeError];
    }

    public static void AddNotAPhotoError(IDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        errors[FieldName] = [PhotoCleaner.NotAPhoto];
    }

    public static IResult NotAPhotoProblem() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [FieldName] = [PhotoCleaner.NotAPhoto] });
}
