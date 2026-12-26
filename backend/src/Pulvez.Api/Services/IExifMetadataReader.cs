namespace Pulvez.Api.Services;

public sealed record ExifMetadataResult(
    DateTime? CapturedAt,
    double? Latitude,
    double? Longitude,
    string? Error);

public interface IExifMetadataReader
{
    Task<IReadOnlyList<ExifMetadataResult>> ExtractAsync(
        IReadOnlyList<string> filePaths,
        CancellationToken cancellationToken);
}
