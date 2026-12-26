namespace Pulvez.Api.Contracts.Lots;

public sealed record LotImageSelectionResponseDto(
    int LotId,
    int ImageId,
    string FileName,
    int ZoneId,
    string State,
    DateTime UpdatedAt);
