namespace Pulvez.Api.Contracts.Images;

public sealed record ZoneImagesPageDto(
    IReadOnlyList<ZoneImageDto> Items,
    int Page,
    int PageSize,
    long TotalCount);
