using Pulvez.Api.Configuration;

namespace Pulvez.Api.Services;

public static class ExifToolExecutableResolver
{
    public static string Resolve(
        ExifToolOptions options,
        string applicationDirectory,
        bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(options);

        var configuredPath = options.ExecutablePath;
        if (isWindows &&
            (string.IsNullOrWhiteSpace(configuredPath) ||
             string.Equals(configuredPath, "exiftool", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(configuredPath, "exiftool.exe", StringComparison.OrdinalIgnoreCase)))
        {
            var bundledExecutable = Path.Combine(applicationDirectory, "exiftool.exe");
            if (File.Exists(bundledExecutable))
            {
                return bundledExecutable;
            }
        }

        return string.IsNullOrWhiteSpace(configuredPath) ? "exiftool" : configuredPath;
    }
}
