namespace Pulvez.Api.Contracts.Lots;

public sealed record LotRequestDto(
    string? Name,
    string? Description,
    int? ZoneId,
    GeoJsonPolygonDto? Boundary);
