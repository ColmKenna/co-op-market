using System.Buffers;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace CoopMarket.Api.Photos;

internal sealed class PhotoCleanerOptions
{
    public const string SectionName = "Photos";
    public const int MaxAllowedConcurrency = 32;

    /// <summary>Maximum number of photos decoded and re-encoded at once.</summary>
    public int MaxConcurrency { get; set; } = DefaultConcurrency;

    internal static int DefaultConcurrency => Math.Clamp(Environment.ProcessorCount, 2, 4);
}

internal static class PhotoCleanerServiceCollectionExtensions
{
    public static IServiceCollection AddPhotoCleaner(this IServiceCollection services)
    {
        services.AddOptions<PhotoCleanerOptions>().BindConfiguration(PhotoCleanerOptions.SectionName)
            .Validate(
                options => options.MaxConcurrency is >= 1 and <= PhotoCleanerOptions.MaxAllowedConcurrency,
                $"Photos:MaxConcurrency must be from 1 to {PhotoCleanerOptions.MaxAllowedConcurrency}.")
            .ValidateOnStart();
        services.AddSingleton<PhotoCleaner>();
        return services;
    }
}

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
    private const int ReadBufferSize = 81920;

    // Unpacked photos are large, so only a few are held in memory together.
    private readonly SemaphoreSlim _turns;
    private readonly Func<SKData, byte[]?> _clean;

    public PhotoCleaner()
        : this(PhotoCleanerOptions.DefaultConcurrency, Clean)
    {
    }

    [ActivatorUtilitiesConstructor]
    public PhotoCleaner(IOptions<PhotoCleanerOptions> options)
        : this((options ?? throw new ArgumentNullException(nameof(options))).Value.MaxConcurrency, Clean)
    {
    }

    internal PhotoCleaner(int maxConcurrency)
        : this(maxConcurrency, Clean)
    {
    }

    internal PhotoCleaner(int maxConcurrency, Func<SKData, byte[]?> clean)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);
        ArgumentNullException.ThrowIfNull(clean);

        MaxConcurrency = maxConcurrency;
        _turns = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        _clean = clean;
    }

    internal int MaxConcurrency { get; }

    /// <returns>The new files, or null when one of them isn't a photo we can use.</returns>
    public async Task<List<byte[]>?> CleanAsync(IEnumerable<IFormFile> uploads, CancellationToken cancellationToken)
    {
        IReadOnlyList<IFormFile> files = uploads as IReadOnlyList<IFormFile> ?? [.. uploads];
        if (files.Count == 0)
            return [];

        if (files.Count == 1)
        {
            await using Stream upload = files[0].OpenReadStream();
            return await CleanAsync(upload, cancellationToken) is { } single ? [single] : null;
        }

        return await CleanBatchAsync(files, cancellationToken);
    }

    /// <returns>The new file, or null when the upload isn't a JPEG, PNG or WebP photo of a sensible size.</returns>
    public async Task<byte[]?> CleanAsync(Stream upload, CancellationToken cancellationToken)
    {
        using MemoryStream? buffered = await ReadUploadAsync(upload, cancellationToken);
        if (buffered is null || buffered.Length == 0)
            return null;

        await _turns.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                buffered.TryGetBuffer(out ArraySegment<byte> bytes);
                using SKData data = SKData.CreateCopy(bytes.AsSpan());
                return _clean(data);
            }, cancellationToken);
        }
        finally
        {
            _turns.Release();
        }
    }

    private async Task<List<byte[]>?> CleanBatchAsync(IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        using var batch = new BatchContext(files.Count, cancellationToken);
        var tasks = new Task[files.Count];
        for (int i = 0; i < files.Count; i++)
            tasks[i] = CleanBatchItemAsync(files[i], i, batch);

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (IsSiblingCancellation(batch))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Volatile.Read(ref batch.InvalidFound) == 1 ? null : AssembleBatchResults(batch.Results);
    }

    private async Task CleanBatchItemAsync(IFormFile file, int index, BatchContext batch)
    {
        try
        {
            await using Stream upload = file.OpenReadStream();
            byte[]? cleaned = await CleanAsync(upload, batch.LinkedCts.Token);
            if (cleaned is not null)
            {
                batch.Results[index] = cleaned;
                return;
            }

            if (Interlocked.Exchange(ref batch.InvalidFound, 1) == 0)
                await batch.LinkedCts.CancelAsync();
        }
        catch (OperationCanceledException) when (IsSiblingCancellation(batch))
        {
            // Another photo in this batch was invalid and cancelled sibling work.
        }
    }

    private static bool IsSiblingCancellation(BatchContext batch) =>
        !batch.CallerToken.IsCancellationRequested && Volatile.Read(ref batch.InvalidFound) == 1;

    private static List<byte[]>? AssembleBatchResults(byte[]?[] results)
    {
        var photos = new List<byte[]>(results.Length);
        foreach (byte[]? result in results)
        {
            if (result is not { } photo)
                return null;
            photos.Add(photo);
        }

        return photos;
    }

    private static async Task<MemoryStream?> ReadUploadAsync(Stream upload, CancellationToken cancellationToken)
    {
        if (upload.CanSeek && upload.Length - upload.Position > MaxUploadBytes)
            return null;

        var buffer = new MemoryStream(GetInitialBufferCapacity(upload));
        byte[] chunk = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
        try
        {
            if (await TryCopyBoundedAsync(upload, buffer, chunk, cancellationToken))
                return buffer;

            buffer.Dispose();
            return null;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private static int GetInitialBufferCapacity(Stream upload) =>
        upload.CanSeek ? (int)Math.Clamp(upload.Length - upload.Position, 0, MaxUploadBytes) : 0;

    private static async Task<bool> TryCopyBoundedAsync(
        Stream upload,
        MemoryStream destination,
        byte[] chunk,
        CancellationToken cancellationToken)
    {
        int totalRead = 0;
        while (true)
        {
            int read = await upload.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (read == 0)
                return true;

            totalRead += read;
            if (totalRead > MaxUploadBytes)
                return false;

            destination.Write(chunk, 0, read);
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

    private sealed class BatchContext(int count, CancellationToken callerToken) : IDisposable
    {
        public CancellationTokenSource LinkedCts { get; } = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        public byte[]?[] Results { get; } = new byte[]?[count];
        public CancellationToken CallerToken { get; } = callerToken;
        public int InvalidFound;

        public void Dispose() => LinkedCts.Dispose();
    }
}
