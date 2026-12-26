namespace Pulvez.Api.Contracts.Images;

public sealed record DesktopImageSelectionResponseDto(
    Guid SelectionId,
    IReadOnlyList<string> FileNames);
