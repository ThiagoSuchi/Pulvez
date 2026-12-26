namespace Pulvez.Api.Contracts.Images;

public sealed record DesktopImageSelectionRequestDto(
    string? DirectoryPath,
    IReadOnlyList<string>? FilePaths);
