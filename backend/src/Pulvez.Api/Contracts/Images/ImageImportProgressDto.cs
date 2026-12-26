namespace Pulvez.Api.Contracts.Images;

public sealed record ImageImportProgressDto(
    long Found,
    long Processed,
    long Imported,
    long Duplicates,
    long Errors,
    string? CurrentFile,
    string? LastError,
    bool IsComplete);
