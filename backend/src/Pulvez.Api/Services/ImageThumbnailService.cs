using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;
using Pulvez.Api.Domain.Entities;

namespace Pulvez.Api.Services;

public sealed class ImageThumbnailService
{
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _processingSlots;
    private readonly object _imageLocksSync = new();
    private readonly Dictionary<int, ImageLockEntry> _imageLocks = [];
    private readonly IImageThumbnailProcessor _processor;
    private readonly ILogger<ImageThumbnailService> _logger;

    public ImageThumbnailService(
        IOptions<ImageThumbnailOptions> options,
        IImageThumbnailProcessor processor,
        ILogger<ImageThumbnailService> logger)
    {
        var value = options.Value;
        if (string.IsNullOrWhiteSpace(value.CacheDirectory))
        {
            throw new InvalidOperationException("A pasta do cache de miniaturas não foi configurada.");
        }

        if (value.MaxConcurrentProcessing < 1)
        {
            throw new InvalidOperationException(
                "O limite de processamento simultâneo de miniaturas deve ser maior que zero.");
        }

        _cacheDirectory = Path.GetFullPath(value.CacheDirectory);
        _processingSlots = new SemaphoreSlim(
            value.MaxConcurrentProcessing,
            value.MaxConcurrentProcessing);
        _processor = processor;
        _logger = logger;
    }

    public async Task<string> GetOrCreateAsync(
        Image image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(image), "A imagem precisa estar persistida.");
        }

        var imageLock = AddImageLockReference(image.Id);
        try
        {
            await imageLock.Semaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            ReleaseImageLockReference(image.Id, imageLock);
            throw;
        }

        try
        {
            var version = GetSourceVersion(image);
            var cachePath = GetCachePath(image.Id, version);
            Directory.CreateDirectory(_cacheDirectory);

            if (await IsUsableCachedJpegAsync(cachePath, cancellationToken))
            {
                return cachePath;
            }

            await _processingSlots.WaitAsync(cancellationToken);
            try
            {
                version = GetSourceVersion(image);
                cachePath = GetCachePath(image.Id, version);
                if (await IsUsableCachedJpegAsync(cachePath, cancellationToken))
                {
                    return cachePath;
                }

                await GenerateAsync(image, version, cachePath, cancellationToken);
                RemoveObsoleteVersions(image.Id, cachePath);
                return cachePath;
            }
            finally
            {
                _processingSlots.Release();
            }
        }
        finally
        {
            imageLock.Semaphore.Release();
            ReleaseImageLockReference(image.Id, imageLock);
        }
    }

    private ImageLockEntry AddImageLockReference(int imageId)
    {
        lock (_imageLocksSync)
        {
            if (!_imageLocks.TryGetValue(imageId, out var entry))
            {
                entry = new ImageLockEntry();
                _imageLocks.Add(imageId, entry);
            }

            entry.ReferenceCount++;
            return entry;
        }
    }

    private void ReleaseImageLockReference(int imageId, ImageLockEntry entry)
    {
        lock (_imageLocksSync)
        {
            entry.ReferenceCount--;
            if (entry.ReferenceCount == 0 &&
                _imageLocks.TryGetValue(imageId, out var current) &&
                ReferenceEquals(current, entry))
            {
                _imageLocks.Remove(imageId);
                entry.Semaphore.Dispose();
            }
        }
    }

    private async Task GenerateAsync(
        Image image,
        SourceVersion version,
        string cachePath,
        CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            image.FilePath,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                BufferSize = 64 * 1024,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            });

        if (source.Length != version.Length)
        {
            throw new IOException("A fotografia original foi alterada durante a geração da miniatura.");
        }

        var signature = new byte[JpegSignature.Length];
        try
        {
            await source.ReadExactlyAsync(signature, cancellationToken);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("O arquivo original não contém um JPEG válido.", exception);
        }

        if (!signature.AsSpan().SequenceEqual(JpegSignature))
        {
            throw new InvalidDataException("O arquivo original não contém um JPEG válido.");
        }

        source.Position = 0;
        var temporaryPath = Path.Combine(
            _cacheDirectory,
            $".{image.Id}-{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var destination = new FileStream(
                             temporaryPath,
                             new FileStreamOptions
                             {
                                 Mode = FileMode.CreateNew,
                                 Access = FileAccess.Write,
                                 Share = FileShare.None,
                                 BufferSize = 64 * 1024,
                                 Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                             }))
            {
                await Task.Run(
                    () => _processor.Generate(source, destination, cancellationToken),
                    cancellationToken);
                await destination.FlushAsync(cancellationToken);
            }

            var currentVersion = GetSourceVersion(image);
            if (currentVersion != version)
            {
                throw new IOException("A fotografia original foi alterada durante a geração da miniatura.");
            }

            if (!await IsUsableCachedJpegAsync(temporaryPath, cancellationToken))
            {
                throw new InvalidDataException("O processamento não gerou uma miniatura JPEG válida.");
            }

            File.Move(temporaryPath, cachePath, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.LogWarning(
                exception,
                "Unable to generate thumbnail for image {ImageId}.",
                image.Id);
            throw;
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath, image.Id);
        }
    }

    private SourceVersion GetSourceVersion(Image image)
    {
        if (string.IsNullOrWhiteSpace(image.FilePath) ||
            !Path.IsPathFullyQualified(image.FilePath))
        {
            throw new InvalidDataException("O caminho da fotografia original é inválido.");
        }

        var fullPath = Path.GetFullPath(image.FilePath);
        var extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("O formato da fotografia original não é JPEG.");
        }

        var attributes = File.GetAttributes(fullPath);
        if (attributes.HasFlag(FileAttributes.Directory) ||
            attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidDataException("O caminho da fotografia original não é um arquivo JPEG regular.");
        }

        var file = new FileInfo(fullPath);
        file.Refresh();
        if (!file.Exists)
        {
            throw new FileNotFoundException("A fotografia original não foi encontrada.", fullPath);
        }

        if (file.Length < JpegSignature.Length)
        {
            throw new InvalidDataException("O arquivo original não contém um JPEG válido.");
        }

        return new SourceVersion(file.Length, file.LastWriteTimeUtc.Ticks);
    }

    private string GetCachePath(int imageId, SourceVersion version) =>
        Path.Combine(
            _cacheDirectory,
            $"{imageId}-{version.Length:x}-{version.LastWriteTimeUtcTicks:x}.jpg");

    private static async Task<bool> IsUsableCachedJpegAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(
                filePath,
                new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.Read,
                    BufferSize = JpegSignature.Length,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                });
            if (stream.Length < JpegSignature.Length)
            {
                return false;
            }

            var signature = new byte[JpegSignature.Length];
            await stream.ReadExactlyAsync(signature, cancellationToken);
            return signature.AsSpan().SequenceEqual(JpegSignature);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private void RemoveObsoleteVersions(int imageId, string currentCachePath)
    {
        foreach (var oldPath in Directory.EnumerateFiles(
                     _cacheDirectory,
                     $"{imageId}-*.jpg",
                     SearchOption.TopDirectoryOnly))
        {
            if (string.Equals(oldPath, currentCachePath, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(oldPath);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    exception,
                    "Unable to remove an obsolete thumbnail for image {ImageId}.",
                    imageId);
            }
        }
    }

    private void DeleteTemporaryFile(string temporaryPath, int imageId)
    {
        try
        {
            File.Delete(temporaryPath);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                exception,
                "Unable to remove a temporary thumbnail for image {ImageId}.",
                imageId);
        }
    }

    private readonly record struct SourceVersion(long Length, long LastWriteTimeUtcTicks);

    private sealed class ImageLockEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int ReferenceCount { get; set; }
    }
}
