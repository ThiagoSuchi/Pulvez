namespace Pulvez.Api.Contracts.Operations;

public sealed record OperationResponseDto(
    int Id,
    string Name,
    string? Description,
    DateTime CreatedAt,
    DateTime UpdatedAt);
