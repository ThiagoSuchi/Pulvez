namespace Pulvez.Api.Configuration;

public sealed class ImageImportOptions
{
    public const string SectionName = "ImageImport";

    public List<string> AllowedRoots { get; set; } = [];
}
