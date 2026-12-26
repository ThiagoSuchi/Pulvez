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
        Assert.Equal(MetadataStatus.Pending, image.MetadataStatus);
    }

    [Fact]
    public async Task UnsupportedAndInvalidFilesAreReportedWithoutStoppingOtherFiles()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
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
        await using var db = fixture.CreateDbContext();
        var image = await db.Images.SingleAsync();
        Assert.Equal("valid.jpeg", image.FileName);
        Assert.Null(image.ZoneId);
    }

    [Fact]
    public async Task ReimportingARegisteredPathCountsItAsDuplicate()
    {
        await using var fixture = await ImageImportFixture.CreateAsync();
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

        public static async Task<ImageImportFixture> CreateAsync()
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
                        services.AddScoped<ImageImportService>();
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseEndpoints(endpoints => endpoints.MapImageImportEndpoints());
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
}
