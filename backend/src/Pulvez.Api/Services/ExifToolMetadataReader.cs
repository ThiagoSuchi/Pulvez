using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;

namespace Pulvez.Api.Services;

public sealed class ExifToolMetadataReader(
    IOptions<ExifToolOptions> options,
    ILogger<ExifToolMetadataReader> logger) : IExifMetadataReader
{
    private static readonly string[] DateFormats =
    [
        "yyyy:MM:dd HH:mm:ss",
        "yyyy:MM:dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
    ];

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public async Task<IReadOnlyList<ExifMetadataResult>> ExtractAsync(
        IReadOnlyList<string> filePaths,
        CancellationToken cancellationToken)
    {
        if (filePaths.Count == 0)
        {
            return [];
        }

        var executablePath = ExifToolExecutableResolver.Resolve(
            options.Value,
            AppContext.BaseDirectory,
            OperatingSystem.IsWindows());
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var executableDirectory = Path.GetDirectoryName(executablePath);
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(executableDirectory))
        {
            startInfo.WorkingDirectory = executableDirectory;
        }

        startInfo.ArgumentList.Add("-json");
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add("-DateTimeOriginal");
        startInfo.ArgumentList.Add("-CreateDate");
        startInfo.ArgumentList.Add("-GPSLatitude");
        startInfo.ArgumentList.Add("-GPSLatitudeRef");
        startInfo.ArgumentList.Add("-GPSLongitude");
        startInfo.ArgumentList.Add("-GPSLongitudeRef");
        startInfo.ArgumentList.Add("--");
        foreach (var filePath in filePaths)
        {
            startInfo.ArgumentList.Add(filePath);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return Failures(filePaths, "Não foi possível iniciar o ExifTool.");
            }
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogWarning(exception, "ExifTool is unavailable at the configured executable path.");
            return Failures(filePaths, "ExifTool não está disponível.");
        }

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        var timeoutSeconds = Math.Max(1, options.Value.TimeoutSeconds);
        using var timeoutSource = new CancellationTokenSource(
            TimeSpan.FromSeconds(timeoutSeconds));
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutSource.Token);

        try
        {
            await process.WaitForExitAsync(linkedSource.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(outputTask, errorTask);

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            logger.LogWarning(
                "ExifTool exceeded its {TimeoutSeconds}-second timeout.",
                timeoutSeconds);
            return Failures(filePaths, "O ExifTool excedeu o tempo limite.");
        }

        var output = await outputTask;
        var errorOutput = await errorTask;
        if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(errorOutput))
        {
            logger.LogWarning(
                "ExifTool exited with code {ExitCode}: {ErrorOutput}",
                process.ExitCode,
                errorOutput);
        }

        var results = ParseOutput(output, filePaths).ToArray();
        for (var index = 0; index < filePaths.Count; index++)
        {
            var warning = FindFileWarning(errorOutput, filePaths[index]);
            if (warning is not null)
            {
                results[index] = results[index] with { Error = warning };
            }
        }

        return results;
    }

    private static IReadOnlyList<ExifMetadataResult> ParseOutput(
        string output,
        IReadOnlyList<string> filePaths)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Failures(filePaths, "O ExifTool retornou uma resposta inválida.");
            }

            var resultsByPath = new Dictionary<string, ExifMetadataResult>(PathComparer);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("SourceFile", out var sourceFile) ||
                    sourceFile.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string normalizedPath;
                try
                {
                    normalizedPath = Path.GetFullPath(sourceFile.GetString()!);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or IOException or NotSupportedException)
                {
                    continue;
                }

                if (item.TryGetProperty("Error", out var errorElement) &&
                    errorElement.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(errorElement.GetString()))
                {
                    resultsByPath[normalizedPath] = Failure(errorElement.GetString()!);
                    continue;
                }

                var capturedAt =
                    ReadDate(item, "DateTimeOriginal") ??
                    ReadDate(item, "CreateDate");
                var latitude = ReadCoordinate(item, "GPSLatitude", "GPSLatitudeRef", 'S');
                var longitude = ReadCoordinate(item, "GPSLongitude", "GPSLongitudeRef", 'W');
                string? metadataError = null;

                if (!IsValidCoordinate(latitude, 90))
                {
                    latitude = null;
                    metadataError = "A latitude EXIF está fora dos limites permitidos.";
                }

                if (!IsValidCoordinate(longitude, 180))
                {
                    longitude = null;
                    metadataError ??= "A longitude EXIF está fora dos limites permitidos.";
                }

                resultsByPath[normalizedPath] = new ExifMetadataResult(
                    capturedAt,
                    latitude,
                    longitude,
                    metadataError);
            }

            return filePaths.Select(filePath =>
            {
                var normalizedPath = Path.GetFullPath(filePath);
                return resultsByPath.TryGetValue(normalizedPath, out var result)
                    ? result
                    : Failure("O ExifTool não retornou metadados para o arquivo.");
            }).ToArray();
        }
        catch (JsonException)
        {
            return Failures(filePaths, "O ExifTool retornou uma resposta inválida.");
        }
    }

    private static DateTime? ReadDate(JsonElement item, string tag)
    {
        if (!item.TryGetProperty(tag, out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return DateTime.TryParseExact(
            element.GetString(),
            DateFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var capturedAt)
            ? capturedAt
            : null;
    }

    private static double? ReadCoordinate(
        JsonElement item,
        string tag,
        string referenceTag,
        char negativeReference)
    {
        if (!item.TryGetProperty(tag, out var element))
        {
            return null;
        }

        double? coordinate = element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetDouble(out var value) => value,
            JsonValueKind.String when double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value) => value,
            _ => null,
        };

        if (coordinate is null || !double.IsFinite(coordinate.Value))
        {
            return null;
        }

        if (item.TryGetProperty(referenceTag, out var reference) &&
            reference.ValueKind == JsonValueKind.String)
        {
            var value = reference.GetString();
            if (string.Equals(value, negativeReference.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                return -Math.Abs(coordinate.Value);
            }

            if (string.Equals(
                    value,
                    negativeReference == 'S' ? "N" : "E",
                    StringComparison.OrdinalIgnoreCase))
            {
                return Math.Abs(coordinate.Value);
            }
        }

        return coordinate;
    }

    private static bool IsValidCoordinate(double? coordinate, double maximum) =>
        coordinate is null ||
        (double.IsFinite(coordinate.Value) && Math.Abs(coordinate.Value) <= maximum);

    private static string? FindFileWarning(string errorOutput, string filePath)
    {
        var pathSuffix = $" - {filePath}";
        foreach (var line in errorOutput.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.EndsWith(pathSuffix, PathComparison))
            {
                continue;
            }

            var message = line[..^pathSuffix.Length];
            var separator = message.IndexOf(": ", StringComparison.Ordinal);
            return separator >= 0 ? message[(separator + 2)..] : message;
        }

        return null;
    }

    private static IReadOnlyList<ExifMetadataResult> Failures(
        IReadOnlyList<string> filePaths,
        string error) =>
        filePaths.Select(_ => Failure(error)).ToArray();

    private static ExifMetadataResult Failure(string error) =>
        new(null, null, null, error);

    private void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            logger.LogError(exception, "Unable to stop the ExifTool process after cancellation.");
        }
    }
}
