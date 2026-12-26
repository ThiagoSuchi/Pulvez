namespace Pulvez.Api.Contracts.Images;

public sealed record ImageImportRequestDto(
    string? DirectoryPath,
    int? ZoneId,
    Guid? SelectionId = null);
