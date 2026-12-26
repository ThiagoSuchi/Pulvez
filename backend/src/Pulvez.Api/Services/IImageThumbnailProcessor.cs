namespace Pulvez.Api.Services;

public interface IImageThumbnailProcessor
{
    void Generate(Stream original, Stream destination, CancellationToken cancellationToken);
}
