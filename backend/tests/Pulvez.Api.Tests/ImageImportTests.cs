using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pulvez.Api.Configuration;
using Pulvez.Api.Contracts.Images;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Endpoints;
using Pulvez.Api.Services;

namespace Pulvez.Api.Tests;

public sealed class ImageImportTests
{
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    [Fact]
    public async Task StoresCaptureDateAndPreciseGpsFromExif()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "metadata")).FullName;
        var filePath = Path.Combine(folder, "drone.jpg");
        await File.WriteAllBytesAsync(filePath, JpegSignature);
        var capturedAt = new DateTime(2025, 4, 3, 2, 1, 0, DateTimeKind.Unspecified);
        metadataReader.SetResult(
            filePath,
            new ExifMetadataResult(capturedAt, -12.3456789012, -54.987654321, null));

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(1, progress.Imported);
        Assert.Equal(0, progress.Errors);
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Equal(capturedAt, image.CapturedAt);
        Assert.Equal(-12.3456789012, image.Latitude);
        Assert.Equal(-54.987654321, image.Longitude);
        Assert.Equal(MetadataStatus.Extracted, image.MetadataStatus);
    }

    [Fact]
    public async Task StoresDateWhenGpsIsMissing()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "no-gps")).FullName;
        var filePath = Path.Combine(folder, "drone.jpg");
        await File.WriteAllBytesAsync(filePath, JpegSignature);
        var capturedAt = new DateTime(2025, 4, 3, 2, 1, 0, DateTimeKind.Unspecified);
        metadataReader.SetResult(filePath, new ExifMetadataResult(capturedAt, null, null, null));

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(1, progress.Imported);
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Equal(capturedAt, image.CapturedAt);
        Assert.Null(image.Latitude);
        Assert.Null(image.Longitude);
        Assert.Equal(MetadataStatus.Extracted, image.MetadataStatus);
    }

    [Fact]
    public async Task LeavesCaptureDateAndCoordinatesNullWhenExifTagsAreMissing()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "no-tags")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "drone.jpg"), JpegSignature);

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(1, progress.Imported);
        Assert.Equal(0, progress.Errors);
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Null(image.CapturedAt);
        Assert.Null(image.Latitude);
        Assert.Null(image.Longitude);
        Assert.Equal(MetadataStatus.Extracted, image.MetadataStatus);
    }

    [Fact]
    public async Task ExifToolUnavailableImportsImageWithFailedMetadataStatus()
    {
        var missingExecutable = Path.Combine(
            Path.GetTempPath(),
            $"pulvez-missing-exiftool-{Guid.NewGuid():N}");
        var metadataReader = new ExifToolMetadataReader(
            Options.Create(new ExifToolOptions { ExecutablePath = missingExecutable }),
            NullLogger<ExifToolMetadataReader>.Instance);
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "tool-missing")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "drone.jpg"), JpegSignature);

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(1, progress.Imported);
        Assert.Equal(1, progress.Errors);
        Assert.Contains("ExifTool", progress.LastError);
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Null(image.CapturedAt);
        Assert.Null(image.Latitude);
        Assert.Null(image.Longitude);
        Assert.Equal(MetadataStatus.Failed, image.MetadataStatus);
    }

    [Fact]
    public async Task ExifFailureForOneImageDoesNotStopTheBatch()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "mixed-exif")).FullName;
        var failedPath = Path.Combine(folder, "broken.jpg");
        var validPath = Path.Combine(folder, "valid.jpg");
        await File.WriteAllBytesAsync(failedPath, JpegSignature);
        await File.WriteAllBytesAsync(validPath, JpegSignature);
        metadataReader.SetResult(
            failedPath,
            new ExifMetadataResult(null, null, null, "File format error."));
        metadataReader.SetResult(validPath, new ExifMetadataResult(null, 1.25, 2.5, null));

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(2, progress.Imported);
        Assert.Equal(1, progress.Errors);
        await using var db = fixture.CreateDbContext();
        var images = await db.Images.OrderBy(image => image.FileName).ToListAsync();
        Assert.Equal(MetadataStatus.Failed, images[0].MetadataStatus);
        Assert.Equal(MetadataStatus.Extracted, images[1].MetadataStatus);
        Assert.Equal(1.25, images[1].Latitude);
        Assert.Equal(2.5, images[1].Longitude);
    }

    [Fact]
    public async Task ExtractsMetadataInBoundedBatches()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "batch")).FullName;
        for (var index = 0; index < 17; index++)
        {
            await File.WriteAllBytesAsync(
                Path.Combine(folder, $"image-{index:D2}.jpg"),
                JpegSignature);
        }

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(17, progress.Imported);
        Assert.Equal([16, 1], metadataReader.Batches.Select(batch => batch.Count).ToArray());
    }

    [Fact]
    public async Task RejectsMissingAndUnauthorizedDirectories()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();

        var missing = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/images/import",
            new ImageImportRequestDto(
                Path.Combine(fixture.ImportRoot, "missing"),
                null));
        var unauthorized = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/images/import",
            new ImageImportRequestDto(Path.GetPathRoot(fixture.ImportRoot), null));

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unauthorized.StatusCode);
    }

    [Fact]
    public async Task EmptyFolderCompletesWithZeroCounts()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "empty")).FullName;

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(0, progress.Found);
        Assert.Equal(0, progress.Imported);
        Assert.Equal(0, progress.Duplicates);
        Assert.Equal(0, progress.Errors);
        Assert.True(progress.IsComplete);
    }

    [Fact]
    public async Task ImportsJpegWithOperationAndZoneWithoutChangingOriginalFile()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "flight")).FullName;
        var filePath = Path.Combine(folder, "drone.JPG");
        await File.WriteAllBytesAsync(filePath, JpegSignature);

        var progress = await fixture.ImportAsync(operationId, folder, zoneId);

        Assert.Equal(1, progress.Found);
        Assert.Equal(1, progress.Imported);
        Assert.Equal(0, progress.Duplicates);
        Assert.Equal(0, progress.Errors);
        Assert.True(progress.IsComplete);
        Assert.True(File.Exists(filePath));
        Assert.Equal(JpegSignature, await File.ReadAllBytesAsync(filePath));

        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Equal(operationId, image.OperationId);
        Assert.Equal(zoneId, image.ZoneId);
        Assert.Equal("drone.JPG", image.FileName);
        Assert.Equal(Path.GetFullPath(filePath), image.FilePath);
        Assert.Equal(JpegSignature.Length, image.FileSize);
        Assert.InRange(image.ImportedAt, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow);
        Assert.Null(image.CapturedAt);
        Assert.Null(image.Latitude);
        Assert.Null(image.Longitude);
        Assert.Equal(MetadataStatus.Extracted, image.MetadataStatus);
    }

    [Fact]
    public async Task ImportsNativeMultipleFileSelectionWithZoneAndPreservesOriginals()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "selected")).FullName;
        var firstPath = Path.Combine(folder, "first.jpg");
        var secondPath = Path.Combine(folder, "second.jpeg");
        await File.WriteAllBytesAsync(firstPath, JpegSignature);
        await File.WriteAllBytesAsync(secondPath, JpegSignature);

        var selection = await fixture.RegisterFilesAsync(firstPath, secondPath);
        Assert.Equal(2, selection.FileNames.Count);
        Assert.Contains("first.jpg", selection.FileNames);
        Assert.Contains("second.jpeg", selection.FileNames);

        var progress = await fixture.ImportSelectionAsync(
            operationId,
            selection.SelectionId,
            zoneId);

        Assert.Equal(2, progress.Found);
        Assert.Equal(2, progress.Imported);
        Assert.Equal(0, progress.Errors);
        Assert.True(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
        Assert.Equal(JpegSignature, await File.ReadAllBytesAsync(firstPath));
        Assert.Equal(JpegSignature, await File.ReadAllBytesAsync(secondPath));

        await using var db = fixture.CreateDbContext();
        var images = await db.Images.OrderBy(image => image.FileName).ToListAsync();
        Assert.Equal(2, images.Count);
        Assert.All(images, image =>
        {
            Assert.Equal(operationId, image.OperationId);
            Assert.Equal(zoneId, image.ZoneId);
            Assert.Null(image.CapturedAt);
            Assert.Null(image.Latitude);
            Assert.Null(image.Longitude);
            Assert.Equal(MetadataStatus.Extracted, image.MetadataStatus);
        });
    }

    [Fact]
    public async Task NativeFolderSelectionIncludesOnlySupportedFilesAtTopLevel()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "native-folder")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "top.jpg"), JpegSignature);
        await File.WriteAllBytesAsync(Path.Combine(folder, "ignored.png"), [0x89, 0x50, 0x4E]);
        var nestedFolder = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(nestedFolder, "nested.jpg"), JpegSignature);

        var selection = await fixture.RegisterFolderAsync(folder);
        Assert.Equal(new[] { "top.jpg" }, selection.FileNames);

        var progress = await fixture.ImportSelectionAsync(operationId, selection.SelectionId);

        Assert.Equal(1, progress.Found);
        Assert.Equal(1, progress.Imported);
        await using var db = fixture.CreateDbContext();
        Assert.Equal(Path.GetFullPath(Path.Combine(folder, "top.jpg")),
            (await db.Images.SingleAsync()).FilePath);
    }

    [Fact]
    public async Task MissingFileInNativeSelectionDoesNotStopOtherFiles()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "partial-selection")).FullName;
        var validPath = Path.Combine(folder, "valid.jpg");
        await File.WriteAllBytesAsync(validPath, JpegSignature);
        var missingPath = Path.Combine(folder, "missing.jpg");
        var corruptPath = Path.Combine(folder, "corrupt.jpg");
        await File.WriteAllBytesAsync(corruptPath, [0x00, 0x01, 0x02]);
        var selection = await fixture.RegisterFilesAsync(validPath, missingPath, corruptPath);

        var progress = await fixture.ImportSelectionAsync(operationId, selection.SelectionId);

        Assert.Equal(3, progress.Found);
        Assert.Equal(3, progress.Processed);
        Assert.Equal(1, progress.Imported);
        Assert.Equal(2, progress.Errors);
        await using var db = fixture.CreateDbContext();
        Assert.Equal(validPath, (await db.Images.SingleAsync()).FilePath);
    }

    [Fact]
    public async Task NativeSelectionReimportIsDuplicateAndDoesNotRepeatExif()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "selected-duplicate")).FullName;
        var filePath = Path.Combine(folder, "photo.jpg");
        await File.WriteAllBytesAsync(filePath, JpegSignature);

        var firstSelection = await fixture.RegisterFilesAsync(filePath);
        var first = await fixture.ImportSelectionAsync(operationId, firstSelection.SelectionId);
        var secondSelection = await fixture.RegisterFilesAsync(filePath);
        var second = await fixture.ImportSelectionAsync(operationId, secondSelection.SelectionId);

        Assert.Equal(1, first.Imported);
        Assert.Equal(1, second.Duplicates);
        Assert.Equal(0, second.Imported);
        Assert.Single(metadataReader.Batches);
        await using var db = fixture.CreateDbContext();
        Assert.Single(await db.Images.ToListAsync());
    }

    [Fact]
    public async Task RejectsNativeSelectionRegistrationWithoutDesktopToken()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "unauthorized-selection")).FullName;
        using var response = await fixture.Client.PostAsJsonAsync(
            "/api/desktop/image-selections",
            new DesktopImageSelectionRequestDto(folder, null));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnsupportedAndInvalidFilesAreReportedWithoutStoppingOtherFiles()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "mixed")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "valid.jpeg"), JpegSignature);
        await File.WriteAllBytesAsync(Path.Combine(folder, "invalid.jpg"), [0x00, 0x01, 0x02]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "unsupported.png"), [0x89, 0x50, 0x4E]);
        var nestedFolder = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(nestedFolder, "nested.jpg"), JpegSignature);

        var progress = await fixture.ImportAsync(operationId, folder);

        Assert.Equal(3, progress.Found);
        Assert.Equal(3, progress.Processed);
        Assert.Equal(1, progress.Imported);
        Assert.Equal(0, progress.Duplicates);
        Assert.Equal(2, progress.Errors);
        Assert.True(progress.IsComplete);
        Assert.Single(metadataReader.Batches);
        Assert.Equal("valid.jpeg", Path.GetFileName(Assert.Single(metadataReader.Batches[0])));
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Equal("valid.jpeg", image.FileName);
        Assert.Null(image.ZoneId);
    }

    [Fact]
    public async Task ReimportingARegisteredPathCountsItAsDuplicate()
    {
        var metadataReader = new FakeExifMetadataReader();
        await using var fixture = await ImageImportFixture.CreateAsync(metadataReader);
        var operationId = await fixture.CreateOperationAsync();
        var otherOperationId = await fixture.CreateOperationAsync("Other operation");
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "duplicate")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "same.jpg"), JpegSignature);

        var first = await fixture.ImportAsync(operationId, folder);
        var second = await fixture.ImportAsync(otherOperationId, folder);

        Assert.Equal(1, first.Imported);
        Assert.Equal(1, second.Found);
        Assert.Equal(1, second.Duplicates);
        Assert.Equal(0, second.Imported);
        Assert.Equal(0, second.Errors);
        Assert.Single(metadataReader.Batches);
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Equal(operationId, image.OperationId);
    }

    [Fact]
    public async Task RejectsZoneFromAnotherOperationAndUnknownOperation()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var otherOperationId = await fixture.CreateOperationAsync("Other operation");
        var foreignZoneId = await fixture.CreateZoneAsync(otherOperationId);
        var folder = Directory.CreateDirectory(Path.Combine(fixture.ImportRoot, "scope")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(folder, "photo.jpg"), JpegSignature);

        var wrongZone = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/images/import",
            new ImageImportRequestDto(folder, foreignZoneId));
        var unknownOperation = await fixture.Client.PostAsJsonAsync(
            "/api/operations/9999/images/import",
            new ImageImportRequestDto(folder, null));

        Assert.Equal(HttpStatusCode.BadRequest, wrongZone.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownOperation.StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.Empty(await db.Images.ToListAsync());
    }

    private sealed class ImageImportFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _dbOptions;
        private readonly IHost _host;
        private const string DesktopToken = "test-desktop-bridge-token";
        private int _operationSequence;

        private ImageImportFixture(
            string importRoot,
            SqliteConnection connection,
            DbContextOptions<AppDbContext> dbOptions,
            IHost host)
        {
            ImportRoot = importRoot;
            _connection = connection;
            _dbOptions = dbOptions;
            _host = host;
            Client = host.GetTestClient();
        }

        public HttpClient Client { get; }

        public string ImportRoot { get; }

        public static async Task<ImageImportFixture> CreateAsync(
            IExifMetadataReader? metadataReader = null)
        {
            var importRoot = Path.Combine(
                Path.GetTempPath(),
                $"pulvez-image-import-{Guid.NewGuid():N}");
            Directory.CreateDirectory(importRoot);

            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
            await connection.OpenAsync();
            var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;

            await using (var db = new AppDbContext(dbOptions))
            {
                await db.Database.EnsureCreatedAsync();
            }

            var imageImportOptions = Options.Create(new ImageImportOptions
            {
                AllowedRoots = [importRoot],
            });
            var desktopBridgeOptions = Options.Create(new DesktopBridgeOptions
            {
                Token = DesktopToken,
            });
            var selectionStore = new ImageImportSelectionStore();
            metadataReader ??= new FakeExifMetadataReader();
            var host = await new HostBuilder()
                .ConfigureWebHost(webHost => webHost
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddRouting();
                        services.AddLogging();
                        services.AddDbContext<AppDbContext>(
                            serviceOptions => serviceOptions.UseSqlite(connection));
                        services.AddSingleton<IOptions<ImageImportOptions>>(imageImportOptions);
                        services.AddSingleton<IOptions<DesktopBridgeOptions>>(desktopBridgeOptions);
                        services.AddSingleton(selectionStore);
                        services.AddSingleton<DesktopImageSelectionService>();
                        services.AddSingleton<IExifMetadataReader>(metadataReader);
                        services.AddScoped<ImageImportService>();
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapDesktopImageSelectionEndpoints();
                            endpoints.MapImageImportEndpoints();
                        });
                    }))
                .StartAsync();

            return new ImageImportFixture(importRoot, connection, dbOptions, host);
        }

        public async Task<int> CreateOperationAsync(string name = "Operation")
        {
            await using var db = CreateDbContext();
            var operation = new Operation
            {
                Name = $"{name} {_operationSequence++}",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };
            db.Operations.Add(operation);
            await db.SaveChangesAsync();
            return operation.Id;
        }

        public async Task<int> CreateZoneAsync(int operationId)
        {
            await using var db = CreateDbContext();
            var zone = new Zone
            {
                OperationId = operationId,
                Name = "Zone",
                CreatedAt = DateTime.UtcNow,
            };
            db.Zones.Add(zone);
            await db.SaveChangesAsync();
            return zone.Id;
        }

        public async Task<ImageImportProgressDto> ImportAsync(
            int operationId,
            string directoryPath,
            int? zoneId = null)
        {
            using var response = await Client.PostAsJsonAsync(
                $"/api/operations/{operationId}/images/import",
                new ImageImportRequestDto(directoryPath, zoneId));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var lines = (await response.Content.ReadAsStringAsync())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.NotEmpty(lines);
            var progress = JsonSerializer.Deserialize<ImageImportProgressDto>(
                    lines[^1],
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException("Import response was empty.");
            Assert.True(lines.Length > 1 || progress.Found == 0);
            return progress;
        }

        public async Task<DesktopImageSelectionResponseDto> RegisterFilesAsync(
            params string[] filePaths)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "/api/desktop/image-selections")
            {
                Content = JsonContent.Create(
                    new DesktopImageSelectionRequestDto(null, filePaths)),
            };
            request.Headers.Add("X-Pulvez-Desktop-Token", DesktopToken);
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<DesktopImageSelectionResponseDto>()
                ?? throw new InvalidOperationException("Selection response was empty.");
        }

        public async Task<DesktopImageSelectionResponseDto> RegisterFolderAsync(string directoryPath)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "/api/desktop/image-selections")
            {
                Content = JsonContent.Create(
                    new DesktopImageSelectionRequestDto(directoryPath, null)),
            };
            request.Headers.Add("X-Pulvez-Desktop-Token", DesktopToken);
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<DesktopImageSelectionResponseDto>()
                ?? throw new InvalidOperationException("Selection response was empty.");
        }

        public async Task<ImageImportProgressDto> ImportSelectionAsync(
            int operationId,
            Guid selectionId,
            int? zoneId = null)
        {
            using var response = await Client.PostAsJsonAsync(
                $"/api/operations/{operationId}/images/import",
                new ImageImportRequestDto(null, zoneId, selectionId));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await ReadProgressAsync(response);
        }

        private static async Task<ImageImportProgressDto> ReadProgressAsync(HttpResponseMessage response)
        {
            var lines = (await response.Content.ReadAsStringAsync())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.NotEmpty(lines);
            var progress = JsonSerializer.Deserialize<ImageImportProgressDto>(
                    lines[^1],
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException("Import response was empty.");
            Assert.True(lines.Length > 1 || progress.Found == 0);
            return progress;
        }

        public AppDbContext CreateDbContext() => new(_dbOptions);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _host.StopAsync();
            _host.Dispose();
            await _connection.DisposeAsync();
            Directory.Delete(ImportRoot, recursive: true);
        }
    }

    private sealed class FakeExifMetadataReader : IExifMetadataReader
    {
        private readonly Dictionary<string, ExifMetadataResult> _results =
            new(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);

        public List<IReadOnlyList<string>> Batches { get; } = [];

        public void SetResult(string filePath, ExifMetadataResult result) =>
            _results[Path.GetFullPath(filePath)] = result;

        public Task<IReadOnlyList<ExifMetadataResult>> ExtractAsync(
            IReadOnlyList<string> filePaths,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Batches.Add(filePaths.ToArray());
            return Task.FromResult<IReadOnlyList<ExifMetadataResult>>(
                filePaths.Select(filePath =>
                    _results.TryGetValue(Path.GetFullPath(filePath), out var result)
                        ? result
                        : new ExifMetadataResult(null, null, null, null)).ToArray());
        }
    }
}
