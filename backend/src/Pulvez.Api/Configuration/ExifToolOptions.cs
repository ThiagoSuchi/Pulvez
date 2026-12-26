namespace Pulvez.Api.Configuration;

public sealed class ExifToolOptions
{
    public const string SectionName = "ExifTool";

    public string ExecutablePath { get; set; } = "exiftool";
    public int TimeoutSeconds { get; set; } = 30;
}
