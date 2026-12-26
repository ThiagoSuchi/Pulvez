using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pulvez.Api.Contracts.Images;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Endpoints;

namespace Pulvez.Api.Tests;

public sealed class ZoneImageQueryTests
{
    private static readonly byte[] JpegBytes =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46,
        0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9,
    ];

    [Fact]
    public async Task ListsOnlyZoneImagesAndOmitsPhysicalFilePaths()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var otherOperationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var otherZoneId = await fixture.CreateZoneAsync(operationId, "Other zone");
        var foreignZoneId = await fixture.CreateZoneAsync(otherOperationId);
        var filePath = "/private/photos/zone-photo.jpg";
        var imageId = await fixture.CreateImageAsync(operationId, zoneId, filePath);
        await fixture.CreateImageAsync(operationId, otherZoneId, "/private/photos/other-zone.jpg");
        await fixture.CreateImageAsync(otherOperationId, foreignZoneId, "/private/photos/foreign.jpg");

        using var response = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images");
        var responseBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(filePath, responseBody);
        Assert.DoesNotContain("filePath", responseBody, StringComparison.OrdinalIgnoreCase);
        var page = await response.Content.ReadFromJsonAsync<ZoneImagesPageDto>();
        Assert.NotNull(page);
        Assert.Equal(1, page.TotalCount);
        var image = Assert.Single(page.Items);
        Assert.Equal(imageId, image.Id);
        Assert.Equal("zone-photo.jpg", image.FileName);
    }

    [Fact]
    public async Task ReturnsPageInCaptureDateAndIdOrderWithTotalCount()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var firstDate = new DateTime(2025, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        var secondDate = new DateTime(2025, 1, 2, 8, 0, 0, DateTimeKind.Utc);
        var firstId = await fixture.CreateImageAsync(
            operationId, zoneId, "/private/one.jpg", firstDate);
        var secondId = await fixture.CreateImageAsync(
            operationId, zoneId, "/private/two.jpg", firstDate);
        var thirdId = await fixture.CreateImageAsync(
            operationId, zoneId, "/private/three.jpg", secondDate);
        var fourthId = await fixture.CreateImageAsync(
            operationId, zoneId, "/private/four.jpg", secondDate);

        var page = await fixture.Client.GetFromJsonAsync<ZoneImagesPageDto>(
            $"/api/operations/{operationId}/zones/{zoneId}/images?page=2&pageSize=2");

        Assert.NotNull(page);
        Assert.Equal(2, page.Page);
        Assert.Equal(2, page.PageSize);
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(new[] { thirdId, fourthId }, page.Items.Select(image => image.Id));
        Assert.DoesNotContain(firstId, page.Items.Select(image => image.Id));
        Assert.DoesNotContain(secondId, page.Items.Select(image => image.Id));
    }

    [Fact]
    public async Task ReturnsImagesWithMissingExifValuesAsNull()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        await fixture.CreateImageAsync(
            operationId,
            zoneId,
            "/private/no-metadata.jpg",
            capturedAt: null,
            latitude: null,
            longitude: null);

        var page = await fixture.Client.GetFromJsonAsync<ZoneImagesPageDto>(
            $"/api/operations/{operationId}/zones/{zoneId}/images");

        Assert.NotNull(page);
        var image = Assert.Single(page.Items);
        Assert.Null(image.CapturedAt);
        Assert.Null(image.Latitude);
        Assert.Null(image.Longitude);
    }

    [Fact]
    public async Task ReturnsNotFoundForUnknownOperationOrZoneOutsideOperation()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var otherOperationId = await fixture.CreateOperationAsync();
        var foreignZoneId = await fixture.CreateZoneAsync(otherOperationId);

        var missingOperation = await fixture.Client.GetAsync(
            "/api/operations/9999/zones/9999/images");
        var missingZone = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/9999/images");
        var foreignZone = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{foreignZoneId}/images");

        Assert.Equal(HttpStatusCode.NotFound, missingOperation.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingZone.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignZone.StatusCode);
    }

    [Fact]
    public async Task RejectsInvalidPageAndExcessivePageSize()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);

        var invalidPage = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images?page=0");
        var excessivePageSize = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images?pageSize=101");

        Assert.Equal(HttpStatusCode.BadRequest, invalidPage.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, excessivePageSize.StatusCode);
    }

    [Fact]
    public async Task StreamsStoredJpegWithCorrectContentTypeWithoutDisclosingPath()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var filePath = await fixture.CreateOriginalFileAsync("original.jpeg", JpegBytes);
        var imageId = await fixture.CreateImageAsync(operationId, zoneId, filePath);

        using var response = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images/{imageId}/content?filePath=%2Fetc%2Fpasswd");
        var content = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal(JpegBytes, content);
        Assert.DoesNotContain(filePath, response.Headers.ToString());
    }

    [Fact]
    public async Task ReturnsNotFoundForUnknownOrWronglyScopedImage()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var otherOperationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var otherZoneId = await fixture.CreateZoneAsync(operationId, "Other zone");
        var foreignZoneId = await fixture.CreateZoneAsync(otherOperationId);
        var filePath = await fixture.CreateOriginalFileAsync("scoped.jpg", JpegBytes);
        var imageId = await fixture.CreateImageAsync(operationId, zoneId, filePath);
        var otherOperationImageId = await fixture.CreateImageAsync(
            otherOperationId,
            foreignZoneId,
            filePath);

        var missingImage = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images/9999/content");
        var wrongZone = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{otherZoneId}/images/{imageId}/content");
        var wrongOperation = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{foreignZoneId}/images/{otherOperationImageId}/content");

        Assert.Equal(HttpStatusCode.NotFound, missingImage.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongZone.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongOperation.StatusCode);
    }

    [Fact]
    public async Task ReturnsNotFoundWhenOriginalFileHasBeenRemoved()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var filePath = await fixture.CreateOriginalFileAsync("removed.jpg", JpegBytes);
        var imageId = await fixture.CreateImageAsync(operationId, zoneId, filePath);
        File.Delete(filePath);

        using var response = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images/{imageId}/content");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RejectsFileWithUnsupportedOrInvalidImageContent()
    {
        await using var fixture = await ZoneImageApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId);
        var unsupportedPath = await fixture.CreateOriginalFileAsync("original.png", JpegBytes);
        var corruptPath = await fixture.CreateOriginalFileAsync("corrupt.jpg", [0x00, 0x01, 0x02]);
        var unsupportedImageId = await fixture.CreateImageAsync(operationId, zoneId, unsupportedPath);
        var corruptImageId = await fixture.CreateImageAsync(operationId, zoneId, corruptPath);

        using var unsupportedResponse = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images/{unsupportedImageId}/content");
        using var corruptResponse = await fixture.Client.GetAsync(
            $"/api/operations/{operationId}/zones/{zoneId}/images/{corruptImageId}/content");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupportedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, corruptResponse.StatusCode);
    }

    private sealed class ZoneImageApiFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _dbOptions;
        private readonly IHost _host;
        private readonly string _fileRoot;

        private ZoneImageApiFixture(
            SqliteConnection connection,
            DbContextOptions<AppDbContext> dbOptions,
            IHost host,
            string fileRoot)
        {
            _connection = connection;
            _dbOptions = dbOptions;
            _host = host;
            _fileRoot = fileRoot;
            Client = host.GetTestClient();
        }

        public HttpClient Client { get; }

        public static async Task<ZoneImageApiFixture> CreateAsync()
        {
            var fileRoot = Path.Combine(
                Path.GetTempPath(),
                $"pulvez-zone-image-files-{Guid.NewGuid():N}");
            Directory.CreateDirectory(fileRoot);

            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
            await connection.OpenAsync();
            var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;

            await using (var db = new AppDbContext(dbOptions))
            {
                await db.Database.EnsureCreatedAsync();
            }

            var host = await new HostBuilder()
                .ConfigureWebHost(webHost => webHost
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddRouting();
                        services.AddDbContext<AppDbContext>(
                            serviceOptions => serviceOptions.UseSqlite(connection));
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseEndpoints(endpoints => endpoints.MapZoneEndpoints());
                    }))
                .StartAsync();

            return new ZoneImageApiFixture(connection, dbOptions, host, fileRoot);
        }

        public async Task<int> CreateOperationAsync()
        {
            await using var db = new AppDbContext(_dbOptions);
            var operation = new Operation { Name = "Test operation" };
            db.Operations.Add(operation);
            await db.SaveChangesAsync();
            return operation.Id;
        }

        public async Task<int> CreateZoneAsync(int operationId, string name = "Test zone")
        {
            await using var db = new AppDbContext(_dbOptions);
            var zone = new Zone { OperationId = operationId, Name = name };
            db.Zones.Add(zone);
            await db.SaveChangesAsync();
            return zone.Id;
        }

        public async Task<int> CreateImageAsync(
            int operationId,
            int zoneId,
            string filePath,
            DateTime? capturedAt = null,
            double? latitude = null,
            double? longitude = null)
        {
            await using var db = new AppDbContext(_dbOptions);
            var image = new Image
            {
                OperationId = operationId,
                ZoneId = zoneId,
                FileName = Path.GetFileName(filePath),
                FilePath = filePath,
                FileSize = 2048,
                CapturedAt = capturedAt,
                Latitude = latitude,
                Longitude = longitude,
                MetadataStatus = capturedAt is null
                    ? MetadataStatus.Pending
                    : MetadataStatus.Extracted,
            };
            db.Images.Add(image);
            await db.SaveChangesAsync();
            return image.Id;
        }

        public async Task<string> CreateOriginalFileAsync(string fileName, byte[] content)
        {
            var filePath = Path.Combine(_fileRoot, fileName);
            await File.WriteAllBytesAsync(filePath, content);
            return filePath;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _host.StopAsync();
            _host.Dispose();
            await _connection.DisposeAsync();
            Directory.Delete(_fileRoot, recursive: true);
        }
    }
}
