using SkiaSharp;

namespace CoopMarket.Api.Photos;

/// <summary>
///     Redraws an uploaded photo as a new JPEG. That drops everything hidden in the file, such as the position
///     where it was taken, and anything that isn't a picture.
/// </summary>
internal sealed class PhotoCleaner
{
    public const int MaxUploadBytes = 10 * 1024 * 1024;
    public const string NotAPhoto = "One of the files isn't a photo we can use. Choose JPEG, PNG or WebP photos.";

    /// <summary>The longest side of a stored photo, in pixels.</summary>
    public const int MaxSide = 1600;

    // A small file can unpack into a huge picture.
    private const long MaxPixels = 50_000_000;
    private const int Quality = 80;

    // Unpacked photos are large, so only a few are held in memory together.
    private readonly SemaphoreSlim _turns = new(2);

    /// <returns>The new files, or null when one of them isn't a photo we can use.</returns>
    public async Task<List<byte[]>?> CleanAsync(IEnumerable<IFormFile> uploads, CancellationToken cancellationToken)
    {
        var photos = new List<byte[]>();
        foreach (IFormFile file in uploads)
        {
            await using Stream upload = file.OpenReadStream();
            if (await CleanAsync(upload, cancellationToken) is not { } photo)
                return null;
            photos.Add(photo);
        }

        return photos;
    }

    /// <returns>The new file, or null when the upload isn't a JPEG, PNG or WebP photo of a sensible size.</returns>
    public async Task<byte[]?> CleanAsync(Stream upload, CancellationToken cancellationToken)
    {
        await _turns.WaitAsync(cancellationToken);
        try
        {
            using SKData data = SKData.Create(upload);
            return data is null ? null : Clean(data);
        }
        finally
        {
            _turns.Release();
        }
    }

    private static byte[]? Clean(SKData data)
    {
        using SKCodec? codec = SKCodec.Create(data);
        if (codec is null ||
            codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp) ||
            (long)codec.Info.Width * codec.Info.Height > MaxPixels)
            return null;

        using SKBitmap? photo = SKBitmap.Decode(codec);
        if (photo is null)
            return null;

        // Phones store a photo sideways and note which way is up.
        SKEncodedOrigin origin = codec.EncodedOrigin;
        bool isSideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int width = isSideways ? photo.Height : photo.Width;
        int height = isSideways ? photo.Width : photo.Height;
        float scale = Math.Min(1f, (float)MaxSide / Math.Max(width, height));

        using SKSurface surface = SKSurface.Create(new SKImageInfo(
            Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale))));
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        canvas.Concat(Upright(origin, photo.Width, photo.Height));
        using SKImage image = SKImage.FromBitmap(photo);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using SKImage result = surface.Snapshot();
        using SKData file = result.Encode(SKEncodedImageFormat.Jpeg, Quality);
        return file.ToArray();
    }

    /// <summary>Turns stored pixels the right way up, for a stored picture of width <paramref name="w" />.</summary>
    private static SKMatrix Upright(SKEncodedOrigin origin, float w, float h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };
}
