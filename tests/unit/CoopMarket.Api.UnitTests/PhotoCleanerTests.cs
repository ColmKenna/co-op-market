using System.Text;
using CoopMarket.Api.Modules.Sharing;
using SkiaSharp;

namespace CoopMarket.Api.UnitTests;

public sealed class PhotoCleanerTests
{
    private const string Secret = "GPS 53.5259 -7.3381";

    private readonly PhotoCleaner _cleaner = new();

    [Fact]
    public async Task Should_DropHiddenDetailsAndTurnThePhotoUpright()
    {
        // Red on the left and blue on the right, with a note that the camera was held sideways.
        byte[] upload = WithExif(Draw(400, 200, SKEncodedImageFormat.Jpeg), orientation: 6);
        Assert.Contains(Secret, Encoding.Latin1.GetString(upload));

        byte[]? cleaned = await CleanAsync(upload);

        Assert.NotNull(cleaned);
        string content = Encoding.Latin1.GetString(cleaned);
        Assert.DoesNotContain(Secret, content);
        Assert.DoesNotContain("Exif", content);
        using SKBitmap photo = SKBitmap.Decode(cleaned);
        Assert.Equal((200, 400), (photo.Width, photo.Height));
        Assert.True(photo.GetPixel(100, 20).Red > 200, "The top should be red.");
        Assert.True(photo.GetPixel(100, 380).Blue > 200, "The bottom should be blue.");
    }

    [Theory]
    [InlineData(1, 400, 200, true, true)]
    [InlineData(2, 400, 200, false, true)]
    [InlineData(3, 400, 200, false, true)]
    [InlineData(4, 400, 200, true, true)]
    [InlineData(5, 200, 400, true, false)]
    [InlineData(6, 200, 400, true, false)]
    [InlineData(7, 200, 400, false, false)]
    [InlineData(8, 200, 400, false, false)]
    public async Task Should_FollowEveryWayUp(byte orientation, int width, int height, bool redFirst, bool leftToRight)
    {
        using SKBitmap photo = SKBitmap.Decode(
            await CleanAsync(WithExif(Draw(400, 200, SKEncodedImageFormat.Jpeg), orientation)));

        Assert.Equal((width, height), (photo.Width, photo.Height));
        SKColor first = leftToRight ? photo.GetPixel(20, height / 2) : photo.GetPixel(width / 2, 20);
        Assert.Equal(redFirst, first.Red > first.Blue);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public async Task Should_MakeASmallerJpeg(SKEncodedImageFormat format)
    {
        byte[]? cleaned = await CleanAsync(Draw(3200, 1000, format));

        using var data = SKData.CreateCopy(cleaned!);
        using SKCodec codec = SKCodec.Create(data);
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        Assert.Equal((1600, 500), (codec.Info.Width, codec.Info.Height));
    }

    [Fact]
    public async Task Should_RefuseWhatIsNotAPhoto()
    {
        byte[] jpeg = Draw(40, 20, SKEncodedImageFormat.Jpeg);

        Assert.Null(await CleanAsync([]));
        Assert.Null(await CleanAsync(Encoding.UTF8.GetBytes("<svg onload=\"alert(1)\"></svg>")));
        Assert.Null(await CleanAsync(jpeg[..20]));
        Assert.Null(await CleanAsync(HugePng()));
    }

    private async Task<byte[]?> CleanAsync(byte[] upload)
    {
        using var stream = new MemoryStream(upload);
        return await _cleaner.CleanAsync(stream, CancellationToken.None);
    }

    private static byte[] Draw(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, width / 2f, height, red);
        }

        using SKData data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>Adds the block where cameras write how they were held, and much else.</summary>
    private static byte[] WithExif(byte[] jpeg, byte orientation)
    {
        byte[] exif =
        [
            .. "Exif\0\0"u8, .. "MM\0*"u8, 0, 0, 0, 8, 0, 1, // one entry
            0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(Secret)
        ];
        int length = exif.Length + 2;
        return [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. exif, .. jpeg[2..]];
    }

    /// <summary>A file of a few bytes that says it is 60,000 pixels wide and high.</summary>
    private static byte[] HugePng()
    {
        byte[] png = Draw(10, 10, SKEncodedImageFormat.Png);
        byte[] header = [.. "IHDR"u8, 0, 0, 0xEA, 0x60, 0, 0, 0xEA, 0x60, .. png[24..29]];
        byte[] checksum = BitConverter.GetBytes(Crc32(header));
        Array.Reverse(checksum);
        return [.. png[..12], .. header, .. checksum, .. png[33..]];
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }

        return ~crc;
    }
}
