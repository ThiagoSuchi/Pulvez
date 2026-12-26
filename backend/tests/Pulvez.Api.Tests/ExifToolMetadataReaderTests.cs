using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;
using Pulvez.Api.Services;

namespace Pulvez.Api.Tests;

public sealed class ExifToolMetadataReaderTests
{
    private const string JpegBase64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAn/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIQAxAAAAH/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/AFP/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEDAQE/AFP/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAECAQE/AFP/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAY/Al//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/IT//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/ID//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/IT//2Q==";

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"pulvez-exiftool-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    [Fact]
    public void ResolvesBundledExecutableForWindowsPublication()
    {
        var applicationDirectory = CreateTemporaryDirectory();
        try
        {
            var bundledExecutable = Path.Combine(applicationDirectory, "exiftool.exe");
            File.WriteAllBytes(bundledExecutable, [0x4D, 0x5A]);

            var resolvedPath = ExifToolExecutableResolver.Resolve(
                new ExifToolOptions(),
                applicationDirectory,
                isWindows: true);

            Assert.Equal(bundledExecutable, resolvedPath);
        }
        finally
        {
            Directory.Delete(applicationDirectory, recursive: true);
        }
    }

    [Fact]
    public void PreservesPathLookupForLinuxEvenIfWindowsBundleExists()
    {
        var applicationDirectory = CreateTemporaryDirectory();
        try
        {
            File.WriteAllBytes(
                Path.Combine(applicationDirectory, "exiftool.exe"),
                [0x4D, 0x5A]);

            var resolvedPath = ExifToolExecutableResolver.Resolve(
                new ExifToolOptions(),
                applicationDirectory,
                isWindows: false);

            Assert.Equal("exiftool", resolvedPath);
        }
        finally
        {
            Directory.Delete(applicationDirectory, recursive: true);
        }
    }

    [Fact]
    public void PreservesConfiguredExecutableOverride()
    {
        var configuredPath = OperatingSystem.IsWindows()
            ? @"C:\Tools\ExifTool\custom.exe"
            : "/opt/tools/custom-exiftool";

        var resolvedPath = ExifToolExecutableResolver.Resolve(
            new ExifToolOptions { ExecutablePath = configuredPath },
            Path.GetTempPath(),
            isWindows: true);

        Assert.Equal(configuredPath, resolvedPath);
    }

    [Fact]
    public async Task ExtractsOriginalDateAndSignedGpsCoordinates()
    {
        await using var fixture = await ExifFixture.CreateAsync();
        await fixture.WriteExifAsync(
            "-DateTimeOriginal=2025:04:03 02:01:00",
            "-GPSLatitude=12.3456789012",
            "-GPSLatitudeRef=S",
            "-GPSLongitude=54.987654321",
            "-GPSLongitudeRef=W");

        var result = await fixture.ExtractAsync();

        Assert.Null(result.Error);
        Assert.Equal(
            new DateTime(2025, 4, 3, 2, 1, 0, DateTimeKind.Unspecified),
            result.CapturedAt);
        Assert.InRange(Math.Abs(result.Latitude!.Value - -12.3456789012), 0, 1e-9);
        Assert.InRange(Math.Abs(result.Longitude!.Value - -54.987654321), 0, 1e-9);
    }

    [Fact]
    public async Task UsesCreateDateWhenDateTimeOriginalIsMissing()
    {
        await using var fixture = await ExifFixture.CreateAsync();
        await fixture.WriteExifAsync("-CreateDate=2024:02:01 10:20:30");

        var result = await fixture.ExtractAsync();

        Assert.Null(result.Error);
        Assert.Equal(
            new DateTime(2024, 2, 1, 10, 20, 30, DateTimeKind.Unspecified),
            result.CapturedAt);
    }

    [Fact]
    public async Task LeavesMissingExifTagsNull()
    {
        await using var fixture = await ExifFixture.CreateAsync();

        var result = await fixture.ExtractAsync();

        Assert.Null(result.Error);
        Assert.Null(result.CapturedAt);
        Assert.Null(result.Latitude);
        Assert.Null(result.Longitude);
    }

    [Fact]
    public async Task KeepsCaptureDateWhenGpsTagsAreMissing()
    {
        await using var fixture = await ExifFixture.CreateAsync();
        await fixture.WriteExifAsync("-DateTimeOriginal=2025:04:03 02:01:00");

        var result = await fixture.ExtractAsync();

        Assert.Null(result.Error);
        Assert.Equal(
            new DateTime(2025, 4, 3, 2, 1, 0, DateTimeKind.Unspecified),
            result.CapturedAt);
        Assert.Null(result.Latitude);
        Assert.Null(result.Longitude);
    }

    [Fact]
    public async Task CorruptFileDoesNotHideMetadataFromOtherFilesInTheBatch()
    {
        await using var fixture = await ExifFixture.CreateAsync();
        await fixture.WriteExifAsync("-DateTimeOriginal=2025:04:03 02:01:00");
        var corruptPath = Path.Combine(fixture.DirectoryPath, "corrupt.jpg");
        await File.WriteAllBytesAsync(corruptPath, [0xFF, 0xD8, 0xFF]);

        var results = await fixture.ExtractFilesAsync(fixture.FilePath, corruptPath);

        Assert.Null(results[0].Error);
        Assert.Equal(
            new DateTime(2025, 4, 3, 2, 1, 0, DateTimeKind.Unspecified),
            results[0].CapturedAt);
        Assert.NotNull(results[1].Error);
    }

    private sealed class ExifFixture : IAsyncDisposable
    {
        private readonly string _directory;
        private readonly string _filePath;

        private ExifFixture(string directory, string filePath)
        {
            _directory = directory;
            _filePath = filePath;
        }

        public string DirectoryPath => _directory;
        public string FilePath => _filePath;

        public static async Task<ExifFixture> CreateAsync()
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                $"pulvez-exiftool-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            var filePath = Path.Combine(directory, "synthetic.jpg");
            await File.WriteAllBytesAsync(filePath, Convert.FromBase64String(JpegBase64));
            return new ExifFixture(directory, filePath);
        }

        public async Task WriteExifAsync(params string[] tags)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "exiftool",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("-overwrite_original");
            foreach (var tag in tags)
            {
                startInfo.ArgumentList.Add(tag);
            }
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add(_filePath);

            using var process = new Process { StartInfo = startInfo };
            Assert.True(process.Start(), "ExifTool did not start.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            var error = await errorTask;
            Assert.True(
                process.ExitCode == 0,
                $"ExifTool failed. stdout: {output}; stderr: {error}");
        }

        public async Task<ExifMetadataResult> ExtractAsync()
        {
            return Assert.Single(await ExtractFilesAsync(_filePath));
        }

        public async Task<IReadOnlyList<ExifMetadataResult>> ExtractFilesAsync(
            params string[] filePaths)
        {
            var reader = new ExifToolMetadataReader(
                Options.Create(new ExifToolOptions()),
                NullLogger<ExifToolMetadataReader>.Instance);
            return await reader.ExtractAsync(filePaths, CancellationToken.None);
        }

        public ValueTask DisposeAsync()
        {
            Directory.Delete(_directory, recursive: true);
            return ValueTask.CompletedTask;
        }

    }
}
