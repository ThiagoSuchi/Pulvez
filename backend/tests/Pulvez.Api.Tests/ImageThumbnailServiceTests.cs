using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Services;
using SkiaSharp;

namespace Pulvez.Api.Tests;

public sealed class ImageThumbnailServiceTests
{
    [Fact]
    public async Task GeneratesBoundedJpegAndPreservesOriginalFile()
    {
        await using var fixture = await ThumbnailFixture.CreateAsync();
        var originalPath = await fixture.WriteImageAsync("wide.jpg", CreateJpeg(1024, 512));
        var originalHash = await File.ReadAllBytesAsync(originalPath);

        var thumbnailPath = await fixture.Service.GetOrCreateAsync(
            fixture.Image(1, originalPath));
        using var thumbnail = SKBitmap.Decode(thumbnailPath);

        Assert.NotNull(thumbnail);
        Assert.Equal(512, thumbnail.Width);
        Assert.Equal(256, thumbnail.Height);
        Assert.Equal(originalHash, await File.ReadAllBytesAsync(originalPath));
        Assert.Empty(Directory.GetFiles(fixture.CacheDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ReusesTheCachedThumbnailWhenSourceVersionIsUnchanged()
    {
        var processor = new CountingProcessor(new SkiaImageThumbnailProcessor());
        await using var fixture = await ThumbnailFixture.CreateAsync(processor);
        var originalPath = await fixture.WriteImageAsync("cached.jpg", CreateJpeg(64, 32));
        var image = fixture.Image(2, originalPath);

        var firstPath = await fixture.Service.GetOrCreateAsync(image);
        var firstWriteTime = File.GetLastWriteTimeUtc(firstPath);
        var secondPath = await fixture.Service.GetOrCreateAsync(image);

        Assert.Equal(firstPath, secondPath);
        Assert.Equal(firstWriteTime, File.GetLastWriteTimeUtc(secondPath));
        Assert.Equal(1, processor.GenerationCount);
    }

    [Fact]
    public async Task InvalidatesCachedThumbnailWhenSourceSizeChanges()
    {
        await using var fixture = await ThumbnailFixture.CreateAsync();
        var originalPath = await fixture.WriteImageAsync("size.jpg", CreateJpeg(64, 32));
        var image = fixture.Image(3, originalPath);
        var firstPath = await fixture.Service.GetOrCreateAsync(image);
        var originalLength = new FileInfo(originalPath).Length;
        var replacement = CreateJpeg(320, 180, usePattern: true);
        Assert.NotEqual(originalLength, replacement.Length);
        await File.WriteAllBytesAsync(originalPath, replacement);

        var secondPath = await fixture.Service.GetOrCreateAsync(image);

        Assert.NotEqual(firstPath, secondPath);
        Assert.False(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
    }

    [Fact]
    public async Task InvalidatesCachedThumbnailWhenSourceWriteTimeChanges()
    {
        await using var fixture = await ThumbnailFixture.CreateAsync();
        var originalPath = await fixture.WriteImageAsync("timestamp.jpg", CreateJpeg(64, 32));
        var image = fixture.Image(4, originalPath);
        var firstPath = await fixture.Service.GetOrCreateAsync(image);
        var firstWriteTime = File.GetLastWriteTimeUtc(originalPath);
        File.SetLastWriteTimeUtc(originalPath, firstWriteTime.AddMinutes(5));

        var secondPath = await fixture.Service.GetOrCreateAsync(image);

        Assert.NotEqual(firstPath, secondPath);
        Assert.False(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
    }

    [Theory]
    [InlineData(1, "red", "green", "blue", "yellow", 32, 16)]
    [InlineData(2, "green", "red", "yellow", "blue", 32, 16)]
    [InlineData(3, "yellow", "blue", "green", "red", 32, 16)]
    [InlineData(4, "blue", "yellow", "red", "green", 32, 16)]
    [InlineData(5, "red", "blue", "green", "yellow", 16, 32)]
    [InlineData(6, "blue", "red", "yellow", "green", 16, 32)]
    [InlineData(7, "yellow", "green", "blue", "red", 16, 32)]
    [InlineData(8, "green", "yellow", "red", "blue", 16, 32)]
    public async Task AppliesExifOrientationAndDoesNotCopyExifMetadata(
        byte orientation,
        string topLeft,
        string topRight,
        string bottomLeft,
        string bottomRight,
        int expectedWidth,
        int expectedHeight)
    {
        await using var fixture = await ThumbnailFixture.CreateAsync();
        var orientedJpeg = AddExifOrientation(
            CreateQuadrantJpeg(),
            orientation);
        var originalPath = await fixture.WriteImageAsync("oriented.jpg", orientedJpeg);
        using (var originalCodec = SKCodec.Create(originalPath))
        {
            Assert.NotNull(originalCodec);
            Assert.Equal((SKEncodedOrigin)orientation, originalCodec.EncodedOrigin);
        }

        var thumbnailPath = await fixture.Service.GetOrCreateAsync(
            fixture.Image(5, originalPath));
        using var thumbnailCodec = SKCodec.Create(thumbnailPath);
        Assert.NotNull(thumbnailCodec);
        Assert.Equal(SKEncodedOrigin.TopLeft, thumbnailCodec.EncodedOrigin);
        var thumbnailBytes = await File.ReadAllBytesAsync(thumbnailPath);
        Assert.False(ContainsSequence(
            thumbnailBytes,
            [0x45, 0x78, 0x69, 0x66, 0x00, 0x00]));

        using var thumbnail = SKBitmap.Decode(thumbnailPath);
        Assert.NotNull(thumbnail);
        Assert.Equal(expectedWidth, thumbnail.Width);
        Assert.Equal(expectedHeight, thumbnail.Height);
        AssertDominantColor(thumbnail.GetPixel(expectedWidth / 4, expectedHeight / 4), topLeft);
        AssertDominantColor(thumbnail.GetPixel(expectedWidth * 3 / 4, expectedHeight / 4), topRight);
        AssertDominantColor(thumbnail.GetPixel(expectedWidth / 4, expectedHeight * 3 / 4), bottomLeft);
        AssertDominantColor(
            thumbnail.GetPixel(expectedWidth * 3 / 4, expectedHeight * 3 / 4),
            bottomRight);
    }

    [Fact]
    public async Task ThrowsFileNotFoundWhenOriginalIsMissing()
    {
        await using var fixture = await ThumbnailFixture.CreateAsync();
        var missingPath = Path.Combine(fixture.OriginalDirectory, "missing.jpg");

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => fixture.Service.GetOrCreateAsync(fixture.Image(6, missingPath)));
    }

    [Fact]
    public async Task RejectsCorruptAndUnsupportedOriginalFiles()
    {
        await using var fixture = await ThumbnailFixture.CreateAsync();
        var corruptPath = await fixture.WriteImageAsync("corrupt.jpg", [0xFF, 0xD8, 0xFF, 0x00]);
        var unsupportedPath = await fixture.WriteImageAsync("unsupported.png", CreateJpeg(8, 8));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Service.GetOrCreateAsync(fixture.Image(7, corruptPath)));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Service.GetOrCreateAsync(fixture.Image(8, unsupportedPath)));

        Assert.Empty(Directory.GetFiles(fixture.CacheDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentRequestsForTheSameImageGenerateOnlyOnce()
    {
        var processor = new CountingProcessor(new SkiaImageThumbnailProcessor());
        await using var fixture = await ThumbnailFixture.CreateAsync(processor);
        var originalPath = await fixture.WriteImageAsync("same.jpg", CreateJpeg(128, 64));
        var image = fixture.Image(9, originalPath);

        var paths = await Task.WhenAll(
            Enumerable.Range(0, 8)
                .Select(_ => fixture.Service.GetOrCreateAsync(image)));

        Assert.All(paths, path => Assert.Equal(paths[0], path));
        Assert.Equal(1, processor.GenerationCount);
        Assert.Empty(Directory.GetFiles(fixture.CacheDirectory, "*.tmp"));
    }

    [Fact]
    public async Task LimitsConcurrentImageProcessing()
    {
        var processor = new BlockingProcessor(CreateJpeg(8, 8));
        await using var fixture = await ThumbnailFixture.CreateAsync(
            processor,
            maxConcurrentProcessing: 2);
        var images = new List<Image>();
        for (var index = 0; index < 5; index++)
        {
            var path = await fixture.WriteImageAsync(
                $"parallel-{index}.jpg",
                CreateJpeg(8 + index, 8));
            images.Add(fixture.Image(20 + index, path));
        }

        var tasks = images
            .Select(image => fixture.Service.GetOrCreateAsync(image))
            .ToArray();
        try
        {
            await processor.TwoGenerationsStarted.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(100);
            Assert.Equal(2, processor.MaximumActiveGenerations);
        }
        finally
        {
            processor.Release();
        }

        await Task.WhenAll(tasks);
        Assert.Equal(2, processor.MaximumActiveGenerations);
        Assert.Empty(Directory.GetFiles(fixture.CacheDirectory, "*.tmp"));
    }

    private static byte[] CreateJpeg(int width, int height, bool usePattern = false)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(
            width,
            height,
            SKColorType.Rgba8888,
            SKAlphaType.Premul));

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = usePattern
                    ? ((x + y) % 2 == 0 ? SKColors.Red : SKColors.Blue)
                    : x < width / 2 ? SKColors.Red : SKColors.Blue;
                bitmap.SetPixel(x, y, color);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        using var output = new MemoryStream();
        encoded.SaveTo(output);
        return output.ToArray();
    }

    private static byte[] CreateQuadrantJpeg()
    {
        const int width = 32;
        const int height = 16;
        using var bitmap = new SKBitmap(new SKImageInfo(
            width,
            height,
            SKColorType.Rgba8888,
            SKAlphaType.Premul));

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = (x < width / 2, y < height / 2) switch
                {
                    (true, true) => SKColors.Red,
                    (false, true) => SKColors.Green,
                    (true, false) => SKColors.Blue,
                    _ => SKColors.Yellow,
                };
                bitmap.SetPixel(x, y, color);
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 100);
        using var output = new MemoryStream();
        encoded.SaveTo(output);
        return output.ToArray();
    }

    private static void AssertDominantColor(SKColor pixel, string expectedColor)
    {
        var isExpected = expectedColor switch
        {
            "red" => pixel.Red > pixel.Green * 1.4 && pixel.Red > pixel.Blue * 1.4,
            "green" => pixel.Green > pixel.Red * 1.4 && pixel.Green > pixel.Blue * 1.4,
            "blue" => pixel.Blue > pixel.Red * 1.4 && pixel.Blue > pixel.Green * 1.4,
            "yellow" => pixel.Red > pixel.Blue * 1.4 && pixel.Green > pixel.Blue * 1.4,
            _ => false,
        };
        Assert.True(isExpected, $"Expected {expectedColor}, received {pixel}.");
    }

    private static bool ContainsSequence(byte[] source, byte[] value)
    {
        for (var index = 0; index <= source.Length - value.Length; index++)
        {
            if (source.AsSpan(index, value.Length).SequenceEqual(value))
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] AddExifOrientation(byte[] jpeg, byte orientation)
    {
        var exif = new byte[]
        {
            0x45, 0x78, 0x69, 0x66, 0x00, 0x00,
            0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x01, 0x00, 0x12, 0x01, 0x03, 0x00, 0x01, 0x00,
            0x00, 0x00, orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        };
        var segment = new byte[exif.Length + 4];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        var segmentLength = exif.Length + 2;
        segment[2] = (byte)(segmentLength >> 8);
        segment[3] = (byte)segmentLength;
        exif.CopyTo(segment, 4);

        var oriented = new byte[jpeg.Length + segment.Length];
        Buffer.BlockCopy(jpeg, 0, oriented, 0, 2);
        Buffer.BlockCopy(segment, 0, oriented, 2, segment.Length);
        Buffer.BlockCopy(jpeg, 2, oriented, 2 + segment.Length, jpeg.Length - 2);
        return oriented;
    }

    private sealed class ThumbnailFixture : IAsyncDisposable
    {
        private readonly string _root;

        private ThumbnailFixture(
            string root,
            string originalDirectory,
            string cacheDirectory,
            ImageThumbnailService service)
        {
            _root = root;
            OriginalDirectory = originalDirectory;
            CacheDirectory = cacheDirectory;
            Service = service;
        }

        public string OriginalDirectory { get; }
        public string CacheDirectory { get; }
        public ImageThumbnailService Service { get; }

        public static Task<ThumbnailFixture> CreateAsync(
            IImageThumbnailProcessor? processor = null,
            int maxConcurrentProcessing = 2)
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                $"pulvez-thumbnails-{Guid.NewGuid():N}");
            var originalDirectory = Path.Combine(root, "originals");
            var cacheDirectory = Path.Combine(root, "cache");
            Directory.CreateDirectory(originalDirectory);
            Directory.CreateDirectory(cacheDirectory);
            var options = Options.Create(new ImageThumbnailOptions
            {
                CacheDirectory = cacheDirectory,
                MaxConcurrentProcessing = maxConcurrentProcessing,
            });
            var service = new ImageThumbnailService(
                options,
                processor ?? new SkiaImageThumbnailProcessor(),
                NullLogger<ImageThumbnailService>.Instance);
            return Task.FromResult(
                new ThumbnailFixture(root, originalDirectory, cacheDirectory, service));
        }

        public Image Image(int id, string filePath) => new()
        {
            Id = id,
            FilePath = filePath,
        };

        public async Task<string> WriteImageAsync(string name, byte[] content)
        {
            var path = Path.Combine(OriginalDirectory, name);
            await File.WriteAllBytesAsync(path, content);
            return path;
        }

        public ValueTask DisposeAsync()
        {
            Directory.Delete(_root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CountingProcessor(IImageThumbnailProcessor inner) : IImageThumbnailProcessor
    {
        private int _generationCount;

        public int GenerationCount => Volatile.Read(ref _generationCount);

        public void Generate(
            Stream original,
            Stream destination,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _generationCount);
            inner.Generate(original, destination, cancellationToken);
        }
    }

    private sealed class BlockingProcessor(byte[] jpeg) : IImageThumbnailProcessor
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _twoGenerationsStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _activeGenerations;
        private int _maximumActiveGenerations;

        public Task TwoGenerationsStarted => _twoGenerationsStarted.Task;
        public int MaximumActiveGenerations => Volatile.Read(ref _maximumActiveGenerations);

        public void Generate(
            Stream original,
            Stream destination,
            CancellationToken cancellationToken)
        {
            var active = Interlocked.Increment(ref _activeGenerations);
            UpdateMaximum(active);
            if (active >= 2)
            {
                _twoGenerationsStarted.TrySetResult();
            }

            try
            {
                _release.Wait(cancellationToken);
                destination.Write(jpeg);
            }
            finally
            {
                Interlocked.Decrement(ref _activeGenerations);
            }
        }

        public void Release() => _release.Set();

        private void UpdateMaximum(int active)
        {
            while (true)
            {
                var current = Volatile.Read(ref _maximumActiveGenerations);
                if (current >= active ||
                    Interlocked.CompareExchange(ref _maximumActiveGenerations, active, current) == current)
                {
                    return;
                }
            }
        }
    }
}
