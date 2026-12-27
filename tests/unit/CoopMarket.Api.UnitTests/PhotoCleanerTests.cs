using System.Text;
using CoopMarket.Api.Photos;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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

    [Fact]
    public async Task Should_ReadUploadStreamAsynchronouslyBeforeAcquiringPermit()
    {
        var firstEnteredClean = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int callCount = 0;

        var cleaner = new PhotoCleaner(1, data =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
            {
                firstEnteredClean.SetResult();
                releaseFirst.Task.GetAwaiter().GetResult();
            }

            return data.ToArray();
        });

        byte[] payload = Draw(40, 20, SKEncodedImageFormat.Jpeg);
        using var firstStream = new AsyncOnlyStream(payload);
        Task<byte[]?> firstTask = cleaner.CleanAsync(firstStream, CancellationToken.None);
        await firstEnteredClean.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondReadCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var secondStream = new AsyncOnlyStream(payload, onCompleted: () => secondReadCompleted.TrySetResult());
        Task<byte[]?> secondTask = cleaner.CleanAsync(secondStream, CancellationToken.None);

        // The second upload must finish async buffering even while the single permit is still held.
        await secondReadCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref callCount));

        releaseFirst.SetResult();
        byte[]?[] results = await Task.WhenAll(firstTask, secondTask);
        Assert.NotNull(results[0]);
        Assert.NotNull(results[1]);
        Assert.Equal(2, Volatile.Read(ref callCount));
    }

    [Fact]
    public async Task Should_RejectStreamExceedingMaxUploadBytes_When_StreamIsNonSeekable()
    {
        int decodeCalls = 0;
        var cleaner = new PhotoCleaner(2, data =>
        {
            Interlocked.Increment(ref decodeCalls);
            return data.ToArray();
        });

        using var oversized = new OversizedAsyncStream(PhotoCleaner.MaxUploadBytes + 1, canSeek: false);
        byte[]? result = await cleaner.CleanAsync(oversized, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, decodeCalls);
    }

    [Fact]
    public async Task Should_RejectStreamExceedingMaxUploadBytes_When_StreamLengthIsMisreported()
    {
        int decodeCalls = 0;
        var cleaner = new PhotoCleaner(2, data =>
        {
            Interlocked.Increment(ref decodeCalls);
            return data.ToArray();
        });

        using var misreported = new OversizedAsyncStream(PhotoCleaner.MaxUploadBytes + 1, canSeek: true, reportedLength: 1024);
        byte[]? result = await cleaner.CleanAsync(misreported, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, decodeCalls);
    }

    [Fact]
    public async Task Should_RejectStreamExceedingMaxUploadBytesWithoutReading_When_StreamIsSeekable()
    {
        int decodeCalls = 0;
        var cleaner = new PhotoCleaner(2, data =>
        {
            Interlocked.Increment(ref decodeCalls);
            return data.ToArray();
        });

        using var oversized = new OversizedAsyncStream(PhotoCleaner.MaxUploadBytes + 1, canSeek: true);
        byte[]? result = await cleaner.CleanAsync(oversized, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, oversized.ReadCalls);
        Assert.Equal(0, decodeCalls);
    }

    [Fact]
    public async Task Should_BoundPeakConcurrentSkiaSharpOperationsToMaxConcurrency()
    {
        const int maxConcurrency = 2;
        const int totalUploads = 6;
        int active = 0;
        int peak = 0;
        var reachedLimit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstWave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cleaner = new PhotoCleaner(maxConcurrency, data =>
        {
            int current = Interlocked.Increment(ref active);
            UpdateMax(ref peak, current);
            try
            {
                if (current == maxConcurrency)
                    reachedLimit.TrySetResult();

                releaseFirstWave.Task.GetAwaiter().GetResult();
                return data.ToArray();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        byte[] payload = Draw(40, 20, SKEncodedImageFormat.Jpeg);
        Task<byte[]?>[] tasks = Enumerable.Range(0, totalUploads)
            .Select(async _ =>
            {
                using var stream = new AsyncOnlyStream(payload);
                return await cleaner.CleanAsync(stream, CancellationToken.None);
            })
            .ToArray();

        await reachedLimit.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseFirstWave.SetResult();

        byte[]?[] results = await Task.WhenAll(tasks);
        Assert.All(results, Assert.NotNull);
        Assert.Equal(maxConcurrency, peak);
    }

    [Fact]
    public async Task Should_HonorCancellationDuringStreamBuffering()
    {
        int decodeCalls = 0;
        var cleaner = new PhotoCleaner(2, data =>
        {
            Interlocked.Increment(ref decodeCalls);
            return data.ToArray();
        });

        using var cts = new CancellationTokenSource();
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var blockingStream = new CancellableBlockingStream(readStarted);

        Task<byte[]?> task = cleaner.CleanAsync(blockingStream, cts.Token);
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, decodeCalls);
    }

    [Fact]
    public async Task Should_HonorCancellationWhileWaitingForPermit()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int decodeCalls = 0;

        var cleaner = new PhotoCleaner(1, data =>
        {
            if (Interlocked.Increment(ref decodeCalls) == 1)
            {
                firstEntered.SetResult();
                releaseFirst.Task.GetAwaiter().GetResult();
            }

            return data.ToArray();
        });

        byte[] payload = Draw(40, 20, SKEncodedImageFormat.Jpeg);
        using var firstStream = new AsyncOnlyStream(payload);
        Task<byte[]?> firstTask = cleaner.CleanAsync(firstStream, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondBuffered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var secondStream = new AsyncOnlyStream(payload, onCompleted: () => secondBuffered.TrySetResult());
        using var cts = new CancellationTokenSource();
        Task<byte[]?> secondTask = cleaner.CleanAsync(secondStream, cts.Token);

        await secondBuffered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondTask);
        releaseFirst.SetResult();
        Assert.NotNull(await firstTask);
        Assert.Equal(1, Volatile.Read(ref decodeCalls));
    }

    [Fact]
    public async Task Should_ReturnEmptyList_When_BatchIsEmpty()
    {
        List<byte[]>? cleaned = await _cleaner.CleanAsync([], CancellationToken.None);

        Assert.NotNull(cleaned);
        Assert.Empty(cleaned);
    }

    [Fact]
    public async Task Should_CleanSinglePhotoBatch_When_PhotoIsValid()
    {
        IFormFile[] files = [new TestFormFile(() => new AsyncOnlyStream(Draw(160, 100, SKEncodedImageFormat.Jpeg)))];

        List<byte[]>? cleaned = await _cleaner.CleanAsync(files, CancellationToken.None);

        Assert.NotNull(cleaned);
        byte[] photo = Assert.Single(cleaned);
        using SKBitmap decoded = SKBitmap.Decode(photo);
        Assert.Equal((160, 100), (decoded.Width, decoded.Height));
    }

    [Fact]
    public async Task Should_ReturnNull_When_SinglePhotoInBatchIsInvalid()
    {
        IFormFile[] files = [new TestFormFile(() => new AsyncOnlyStream(Encoding.UTF8.GetBytes("not a valid photo")))];

        List<byte[]>? cleaned = await _cleaner.CleanAsync(files, CancellationToken.None);

        Assert.Null(cleaned);
    }

    [Fact]
    public async Task Should_CleanMultiplePhotosInParallelAndPreserveInputOrder()
    {
        int[] widths = [100, 120, 140, 160, 180];
        int[] delaysMs = [80, 60, 40, 20, 0];
        IFormFile[] files = widths.Select((width, index) =>
            (IFormFile)new TestFormFile(() => new AsyncOnlyStream(Draw(width, 100, SKEncodedImageFormat.Jpeg), delaysMs[index])))
            .ToArray();

        var cleaner = new PhotoCleaner(maxConcurrency: 4);
        List<byte[]>? cleaned = await cleaner.CleanAsync(files, CancellationToken.None);

        Assert.NotNull(cleaned);
        Assert.Equal(widths.Length, cleaned.Count);
        for (int i = 0; i < widths.Length; i++)
        {
            using SKBitmap decoded = SKBitmap.Decode(cleaned[i]);
            Assert.Equal(widths[i], decoded.Width);
            Assert.Equal(100, decoded.Height);
        }
    }

    [Fact]
    public async Task Should_CancelSiblingTasksAndReturnNull_When_OnePhotoInBatchIsInvalid()
    {
        int siblingCancelled = 0;
        var siblingReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IFormFile[] files =
        [
            new TestFormFile(() => new CancellableBlockingStream(siblingReadStarted, onCancelled: () => Interlocked.Increment(ref siblingCancelled))),
            new TestFormFile(() => new AsyncOnlyStream(Encoding.UTF8.GetBytes("not a valid photo"))),
            new TestFormFile(() => new CancellableBlockingStream(onCancelled: () => Interlocked.Increment(ref siblingCancelled)))
        ];

        var cleaner = new PhotoCleaner(maxConcurrency: 2);
        List<byte[]>? result = await cleaner.CleanAsync(files, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(result);
        Assert.True(Volatile.Read(ref siblingCancelled) >= 1, "Expected sibling tasks to be cancelled on first invalid photo.");
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsBatch()
    {
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IFormFile[] files =
        [
            new TestFormFile(() => new CancellableBlockingStream(readStarted)),
            new TestFormFile(() => new CancellableBlockingStream())
        ];

        using var cts = new CancellationTokenSource();
        var cleaner = new PhotoCleaner(maxConcurrency: 2);
        Task<List<byte[]>?> task = cleaner.CleanAsync(files, cts.Token);

        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public void Should_ValidateMaxConcurrency_InConstructorAndDependencyInjection()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PhotoCleaner(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PhotoCleaner(-2));

        IConfiguration validConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Photos:MaxConcurrency"] = "3" })
            .Build();
        var validServices = new ServiceCollection();
        validServices.AddSingleton(validConfig);
        validServices.AddPhotoCleaner();
        using ServiceProvider validProvider = validServices.BuildServiceProvider();

        PhotoCleaner first = validProvider.GetRequiredService<PhotoCleaner>();
        PhotoCleaner second = validProvider.GetRequiredService<PhotoCleaner>();
        Assert.Same(first, second);
        Assert.Equal(3, first.MaxConcurrency);

        IConfiguration invalidConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Photos:MaxConcurrency"] = "0" })
            .Build();
        var invalidServices = new ServiceCollection();
        invalidServices.AddSingleton(invalidConfig);
        invalidServices.AddPhotoCleaner();
        using ServiceProvider invalidProvider = invalidServices.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => invalidProvider.GetRequiredService<IOptions<PhotoCleanerOptions>>().Value);
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < candidate)
        {
            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
                break;
        }
    }

    private sealed class TestFormFile(Func<Stream> openStream) : IFormFile
    {
        public string ContentType => "image/jpeg";
        public string ContentDisposition => "form-data; name=\"photos\"; filename=\"photo.jpg\"";
        public IHeaderDictionary Headers => new HeaderDictionary();
        public long Length => 0;
        public string Name => "photos";
        public string FileName => "photo.jpg";
        public Stream OpenReadStream() => openStream();
        public void CopyTo(Stream target) => throw new NotSupportedException();
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class AsyncOnlyStream(byte[] payload, int delayMs = 0, Action? onCompleted = null) : Stream
    {
        private int _position;
        private bool _delayed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Synchronous Read is not allowed.");

        public override int Read(Span<byte> buffer) =>
            throw new InvalidOperationException("Synchronous Read is not allowed.");

        public override int ReadByte() =>
            throw new InvalidOperationException("Synchronous ReadByte is not allowed.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_delayed && delayMs > 0)
            {
                _delayed = true;
                await Task.Delay(delayMs, cancellationToken);
            }
            else
            {
                await Task.Yield();
            }

            cancellationToken.ThrowIfCancellationRequested();
            int remaining = payload.Length - _position;
            if (remaining <= 0)
            {
                onCompleted?.Invoke();
                return 0;
            }

            int toCopy = Math.Min(buffer.Length, Math.Min(remaining, 4096));
            payload.AsSpan(_position, toCopy).CopyTo(buffer.Span);
            _position += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class OversizedAsyncStream(long totalBytes, bool canSeek, long? reportedLength = null) : Stream
    {
        private long _position;

        public int ReadCalls { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => canSeek;
        public override bool CanWrite => false;
        public override long Length => canSeek ? (reportedLength ?? totalBytes) : throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Synchronous Read is not allowed.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            long remaining = totalBytes - _position;
            if (remaining <= 0)
                return 0;

            int toCopy = (int)Math.Min(buffer.Length, remaining);
            buffer.Span[..toCopy].Fill(0xAB);
            _position += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CancellableBlockingStream(
        TaskCompletionSource? readStarted = null,
        Action? onCancelled = null) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Synchronous Read is not allowed.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readStarted?.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            catch (OperationCanceledException)
            {
                onCancelled?.Invoke();
                throw;
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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
