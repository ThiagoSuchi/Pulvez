namespace Pulvez.Api.Contracts.Zones;

public sealed record ZoneResponseDto(
    int Id,
    int OperationId,
    string Name,
    DateTime CreatedAt);
