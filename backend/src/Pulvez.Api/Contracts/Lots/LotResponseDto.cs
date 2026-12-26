namespace Pulvez.Api.Contracts.Lots;

public sealed record LotResponseDto(
    int Id,
    int OperationId,
    int? ZoneId,
    string? ZoneName,
    string Name,
    string? Description,
    GeoJsonPolygonDto? Boundary,
    DateTime CreatedAt,
    bool IsDeleted,
    DateTime? DeletedAt);
