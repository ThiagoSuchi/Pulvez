using SkiaSharp;

namespace Pulvez.Api.Services;

public sealed class SkiaImageThumbnailProcessor : IImageThumbnailProcessor
{
    private const int MaximumDecodeDimension = 1024;
    private const int MaximumDimension = 512;
    private const int JpegQuality = 80;

    public void Generate(
        Stream original,
        Stream destination,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var codec = SKCodec.Create(original, out var codecResult);
        if (codec is null || codecResult != SKCodecResult.Success)
        {
            throw new InvalidDataException("O arquivo não contém uma imagem JPEG válida.");
        }

        var sourceInfo = codec.Info;
        if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0)
        {
            throw new InvalidDataException("A imagem JPEG possui dimensões inválidas.");
        }

        var origin = codec.EncodedOrigin;
        var decodeScale = Math.Min(
            1d,
            (double)MaximumDecodeDimension / Math.Max(sourceInfo.Width, sourceInfo.Height));
        var decodeWidth = Math.Max(1, (int)Math.Floor(sourceInfo.Width * decodeScale));
        var decodeHeight = Math.Max(1, (int)Math.Floor(sourceInfo.Height * decodeScale));
        var decodeInfo = new SKImageInfo(
            decodeWidth,
            decodeHeight,
            SKColorType.Rgba8888,
            SKAlphaType.Premul);

        using var decoded = SKBitmap.Decode(codec, decodeInfo);
        if (decoded is null)
        {
            throw new InvalidDataException("Não foi possível decodificar a imagem JPEG.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var oriented = ApplyOrientation(decoded, origin);
        var orientedWidth = oriented.Width;
        var orientedHeight = oriented.Height;
        var scale = Math.Min(
            1d,
            (double)MaximumDimension / Math.Max(orientedWidth, orientedHeight));
        var thumbnailWidth = Math.Max(1, (int)Math.Floor(orientedWidth * scale));
        var thumbnailHeight = Math.Max(1, (int)Math.Floor(orientedHeight * scale));
        using var resized = oriented.Resize(
            new SKImageInfo(
                thumbnailWidth,
                thumbnailHeight,
                SKColorType.Rgba8888,
                SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None))
            ?? throw new InvalidDataException("Não foi possível redimensionar a imagem JPEG.");
        using var thumbnail = SKImage.FromBitmap(resized);
        using var encoded = thumbnail.Encode(SKEncodedImageFormat.Jpeg, JpegQuality)
            ?? throw new InvalidDataException("Não foi possível codificar a miniatura JPEG.");

        encoded.SaveTo(destination);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static SKBitmap ApplyOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        var swapsDimensions = origin is
            SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or
            SKEncodedOrigin.LeftBottom;
        var width = swapsDimensions ? source.Height : source.Width;
        var height = swapsDimensions ? source.Width : source.Height;
        var destination = new SKBitmap(new SKImageInfo(
            width,
            height,
            SKColorType.Rgba8888,
            SKAlphaType.Premul));
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var (destinationX, destinationY) = origin switch
                {
                    SKEncodedOrigin.TopRight => (source.Width - 1 - x, y),
                    SKEncodedOrigin.BottomRight => (source.Width - 1 - x, source.Height - 1 - y),
                    SKEncodedOrigin.BottomLeft => (x, source.Height - 1 - y),
                    SKEncodedOrigin.LeftTop => (y, x),
                    SKEncodedOrigin.RightTop => (source.Height - 1 - y, x),
                    SKEncodedOrigin.RightBottom =>
                        (source.Height - 1 - y, source.Width - 1 - x),
                    SKEncodedOrigin.LeftBottom => (y, source.Width - 1 - x),
                    _ => (x, y),
                };
                destination.SetPixel(destinationX, destinationY, source.GetPixel(x, y));
            }
        }

        return destination;
    }
}
