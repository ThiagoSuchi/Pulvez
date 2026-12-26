namespace Pulvez.Api.Contracts.Images;

public sealed record ZoneImageDto(
    int Id,
    string FileName,
    long FileSize,
    DateTime? CapturedAt,
    double? Latitude,
    double? Longitude,
    DateTime ImportedAt,
    string MetadataStatus);
