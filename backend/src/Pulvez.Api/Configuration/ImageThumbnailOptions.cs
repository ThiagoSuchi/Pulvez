namespace Pulvez.Api.Configuration;

public sealed class ImageThumbnailOptions
{
    public string CacheDirectory { get; set; } = string.Empty;
    public int MaxConcurrentProcessing { get; set; } = 2;
}
