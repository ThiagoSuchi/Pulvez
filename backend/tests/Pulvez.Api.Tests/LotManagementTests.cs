using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Text.Json;
using Pulvez.Api.Contracts.Lots;
using Pulvez.Api.Data;
using Pulvez.Api.Data.Migrations;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Endpoints;

namespace Pulvez.Api.Tests;

public sealed class LotManagementTests
{
    private const string InitialMigration = "20261224203233_InitialCreate";

    [Fact]
    public async Task SoftDeleteHidesLotAndRestorePreservesBoundarySelectionsAndImageFile()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId, "North");
        var polygon = CreatePolygon();
        var lotId = await fixture.CreateLotAsync(operationId, zoneId, polygon);
        var filePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.jpg");
        await File.WriteAllTextAsync(filePath, "not-an-image");

        int[] imageIds;
        DateTime[] selectionTimestamps;
        try
        {
            imageIds = await fixture.CreateImagesWithSelectionsAsync(
                operationId,
                zoneId,
                lotId,
                filePath);
            await using (var db = fixture.CreateDbContext())
            {
                selectionTimestamps = await db.LotImageSelections
                    .Where(selection => selection.LotId == lotId)
                    .OrderBy(selection => selection.ImageId)
                    .Select(selection => selection.UpdatedAt)
                    .ToArrayAsync();
            }

            var deleteResponse = await fixture.Client.DeleteAsync(
                $"/api/operations/{operationId}/lots/{lotId}");
            Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
            Assert.True(File.Exists(filePath));

            var activeLots = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
                $"/api/operations/{operationId}/lots");
            Assert.NotNull(activeLots);
            Assert.Empty(activeLots);

            var deletedLots = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
                $"/api/operations/{operationId}/lots/deleted");
            Assert.NotNull(deletedLots);
            var deletedLot = Assert.Single(deletedLots);
            Assert.Equal(lotId, deletedLot.Id);
            Assert.True(deletedLot.IsDeleted);
            Assert.NotNull(deletedLot.DeletedAt);
            Assert.Equal("North", deletedLot.ZoneName);
            Assert.True(JsonElement.DeepEquals(
                polygon.Coordinates,
                deletedLot.Boundary!.Coordinates));

            await using (var db = fixture.CreateDbContext())
            {
                var lot = await db.Lots.SingleAsync(item => item.Id == lotId);
                Assert.True(lot.IsDeleted);
                Assert.NotNull(lot.DeletedAt);
                using var storedBoundary = JsonDocument.Parse(lot.BoundaryGeoJson!);
                Assert.True(JsonElement.DeepEquals(
                    polygon.Coordinates,
                    storedBoundary.RootElement.GetProperty("coordinates")));
                Assert.Equal(3, await db.Images.CountAsync(image => image.OperationId == operationId));

                var selections = await db.LotImageSelections
                    .Where(selection => selection.LotId == lotId)
                    .OrderBy(selection => selection.ImageId)
                    .ToArrayAsync();
                Assert.Equal(3, selections.Length);
                Assert.Equal(
                    [LotImageSelectionState.Automatic, LotImageSelectionState.ManualIncluded,
                        LotImageSelectionState.ManualExcluded],
                    selections.Select(selection => selection.State));
                Assert.Equal(selectionTimestamps, selections.Select(selection => selection.UpdatedAt));
                Assert.All(selections, selection => Assert.Contains(selection.ImageId, imageIds));
            }

            var restoreResponse = await fixture.Client.PostAsync(
                $"/api/operations/{operationId}/lots/{lotId}/restore",
                content: null);
            Assert.Equal(HttpStatusCode.OK, restoreResponse.StatusCode);
            Assert.True(File.Exists(filePath));

            var restoredLots = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
                $"/api/operations/{operationId}/lots");
            Assert.NotNull(restoredLots);
            var restored = Assert.Single(restoredLots);
            Assert.Equal(lotId, restored.Id);
            Assert.False(restored.IsDeleted);
            Assert.Null(restored.DeletedAt);
            Assert.Equal("North", restored.ZoneName);

            var trash = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
                $"/api/operations/{operationId}/lots/deleted");
            Assert.NotNull(trash);
            Assert.Empty(trash);

            await using var restoredDb = fixture.CreateDbContext();
            Assert.Equal(3, await restoredDb.LotImageSelections.CountAsync(
                selection => selection.LotId == lotId));
            Assert.Equal(3, await restoredDb.Images.CountAsync(image => image.OperationId == operationId));
        }
        finally
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
    }

    [Fact]
    public async Task LotRoutesDoNotAllowAccessThroughAnotherOperation()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var firstOperationId = await fixture.CreateOperationAsync("First");
        var secondOperationId = await fixture.CreateOperationAsync("Second");
        var zoneId = await fixture.CreateZoneAsync(firstOperationId, "North");
        var lotId = await fixture.CreateLotAsync(firstOperationId, zoneId);

        var get = await fixture.Client.GetAsync(
            $"/api/operations/{secondOperationId}/lots/{lotId}");
        var update = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{secondOperationId}/lots/{lotId}",
            new LotRequestDto("Changed", null, zoneId, null));
        var delete = await fixture.Client.DeleteAsync(
            $"/api/operations/{secondOperationId}/lots/{lotId}");
        var restore = await fixture.Client.PostAsync(
            $"/api/operations/{secondOperationId}/lots/{lotId}/restore",
            content: null);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, restore.StatusCode);

        await using var db = fixture.CreateDbContext();
        var lot = await db.Lots.SingleAsync(item => item.Id == lotId);
        Assert.Equal("Lot", lot.Name);
        Assert.False(lot.IsDeleted);
    }

    [Fact]
    public async Task LotCrudCreatesListsAndUpdatesWithinOperationAndRejectsForeignZone()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync("First operation");
        var otherOperationId = await fixture.CreateOperationAsync("Second operation");
        var zoneId = await fixture.CreateZoneAsync(operationId, "North");
        var otherZoneId = await fixture.CreateZoneAsync(otherOperationId, "South");

        var create = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/lots",
            new LotRequestDto("Lot 01", "First description", zoneId, null));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<LotResponseDto>();
        Assert.NotNull(created);
        Assert.Equal(operationId, created.OperationId);
        Assert.Equal(zoneId, created.ZoneId);
        Assert.Equal("North", created.ZoneName);
        Assert.Equal("Lot 01", created.Name);

        var listed = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
            $"/api/operations/{operationId}/lots");
        Assert.NotNull(listed);
        Assert.Equal(created.Id, Assert.Single(listed).Id);

        var update = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{operationId}/lots/{created.Id}",
            new LotRequestDto("Lot Updated", "Updated description", zoneId, null));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = await update.Content.ReadFromJsonAsync<LotResponseDto>();
        Assert.NotNull(updated);
        Assert.Equal("Lot Updated", updated.Name);
        Assert.Equal("Updated description", updated.Description);
        Assert.Equal("North", updated.ZoneName);

        var foreignZone = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/lots",
            new LotRequestDto("Invalid lot", null, otherZoneId, null));
        Assert.Equal(HttpStatusCode.BadRequest, foreignZone.StatusCode);

        var missingZone = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/lots",
            new LotRequestDto("Unzoned lot", null, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, missingZone.StatusCode);

        await using var db = fixture.CreateDbContext();
        var stored = await db.Lots.SingleAsync();
        Assert.Equal("Lot Updated", stored.Name);
        Assert.Equal("Updated description", stored.Description);
        Assert.Equal(zoneId, stored.ZoneId);
    }

    [Fact]
    public async Task RestoreOfActiveLotReturnsConflictAndDeletedLotCannotBeEditedNormally()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId, "North");
        var lotId = await fixture.CreateLotAsync(operationId, zoneId);

        var alreadyActive = await fixture.Client.PostAsync(
            $"/api/operations/{operationId}/lots/{lotId}/restore",
            content: null);
        Assert.Equal(HttpStatusCode.Conflict, alreadyActive.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await fixture.Client.DeleteAsync($"/api/operations/{operationId}/lots/{lotId}")).StatusCode);

        var deletedEdit = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{operationId}/lots/{lotId}",
            new LotRequestDto("Changed", null, zoneId, null));
        Assert.Equal(HttpStatusCode.NotFound, deletedEdit.StatusCode);
    }

    [Fact]
    public async Task LegacyLotWithoutZoneCanBeDeletedAndRestoredWithoutCreatingImageSelections()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var lotId = await fixture.CreateLotAsync(operationId, zoneId: null);
        var imageId = await fixture.CreateImageAsync(operationId, zoneId: null);

        var delete = await fixture.Client.DeleteAsync(
            $"/api/operations/{operationId}/lots/{lotId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var normalList = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
            $"/api/operations/{operationId}/lots");
        Assert.NotNull(normalList);
        Assert.Empty(normalList);

        var trash = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
            $"/api/operations/{operationId}/lots/deleted");
        Assert.NotNull(trash);
        var deletedLot = Assert.Single(trash);
        Assert.True(deletedLot.IsDeleted);
        Assert.Null(deletedLot.ZoneId);
        Assert.NotNull(deletedLot.DeletedAt);

        var newSelection = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{operationId}/lots/{lotId}/images/{imageId}/selection",
            new LotImageSelectionRequestDto("ManualIncluded"));
        Assert.Equal(HttpStatusCode.NotFound, newSelection.StatusCode);

        var restore = await fixture.Client.PostAsync(
            $"/api/operations/{operationId}/lots/{lotId}/restore",
            content: null);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);

        var restoredList = await fixture.Client.GetFromJsonAsync<LotResponseDto[]>(
            $"/api/operations/{operationId}/lots");
        Assert.NotNull(restoredList);
        var restoredLot = Assert.Single(restoredList);
        Assert.False(restoredLot.IsDeleted);
        Assert.Null(restoredLot.ZoneId);
        Assert.Null(restoredLot.DeletedAt);

        await using var db = fixture.CreateDbContext();
        var storedLot = await db.Lots.SingleAsync(item => item.Id == lotId);
        Assert.Null(storedLot.ZoneId);
        Assert.Equal(imageId, (await db.Images.SingleAsync()).Id);
        Assert.Empty(await db.LotImageSelections.ToListAsync());
    }

    [Fact]
    public async Task ZoneForeignKeyPreventsDeletedLotFromChangingToAnotherOperationsZone()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var otherOperationId = await fixture.CreateOperationAsync("Other operation");
        var zoneId = await fixture.CreateZoneAsync(operationId, "North");
        var otherZoneId = await fixture.CreateZoneAsync(otherOperationId, "South");
        var lotId = await fixture.CreateLotAsync(operationId, zoneId);
        Assert.Equal(HttpStatusCode.NoContent,
            (await fixture.Client.DeleteAsync($"/api/operations/{operationId}/lots/{lotId}")).StatusCode);

        await using (var db = fixture.CreateDbContext())
        {
            await Assert.ThrowsAsync<SqliteException>(() =>
                db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE Lots SET ZoneId = {otherZoneId} WHERE Id = {lotId};"));
        }

        var restore = await fixture.Client.PostAsync(
            $"/api/operations/{operationId}/lots/{lotId}/restore",
            content: null);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);

        await using var verify = fixture.CreateDbContext();
        var restored = await verify.Lots.SingleAsync(item => item.Id == lotId);
        Assert.False(restored.IsDeleted);
        Assert.Null(restored.DeletedAt);
        Assert.Equal(zoneId, restored.ZoneId);
    }

    [Fact]
    public async Task FailedSoftDeleteAndRestoreLeaveLotStateUnchanged()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId, "North");
        var lotId = await fixture.CreateLotAsync(operationId, zoneId);

        await using (var db = fixture.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER RejectLotSoftDelete
                BEFORE UPDATE OF IsDeleted ON Lots
                WHEN OLD.IsDeleted = 0 AND NEW.IsDeleted = 1
                BEGIN
                    SELECT RAISE(ABORT, 'Simulated soft-delete failure');
                END;
                """);
        }

        var failedDelete = await fixture.Client.DeleteAsync(
            $"/api/operations/{operationId}/lots/{lotId}");
        Assert.Equal(HttpStatusCode.InternalServerError, failedDelete.StatusCode);

        await using (var db = fixture.CreateDbContext())
        {
            var lot = await db.Lots.SingleAsync(item => item.Id == lotId);
            Assert.False(lot.IsDeleted);
            Assert.Null(lot.DeletedAt);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectLotSoftDelete;");
        }

        Assert.Equal(HttpStatusCode.NoContent,
            (await fixture.Client.DeleteAsync($"/api/operations/{operationId}/lots/{lotId}")).StatusCode);

        await using (var db = fixture.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER RejectLotRestore
                BEFORE UPDATE OF IsDeleted ON Lots
                WHEN OLD.IsDeleted = 1 AND NEW.IsDeleted = 0
                BEGIN
                    SELECT RAISE(ABORT, 'Simulated restore failure');
                END;
                """);
        }

        var failedRestore = await fixture.Client.PostAsync(
            $"/api/operations/{operationId}/lots/{lotId}/restore",
            content: null);
        Assert.Equal(HttpStatusCode.InternalServerError, failedRestore.StatusCode);

        await using var verify = fixture.CreateDbContext();
        var stillDeleted = await verify.Lots.SingleAsync(item => item.Id == lotId);
        Assert.True(stillDeleted.IsDeleted);
        Assert.NotNull(stillDeleted.DeletedAt);
    }

    [Fact]
    public async Task DatabaseMigrationPreservesLegacyLotsImagesAndUnresolvedLotLinks()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(InitialMigration);

        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Operations (Id, Name, Description, CreatedAt, UpdatedAt)
            VALUES (1, 'Existing operation', NULL, '2026-01-01', '2026-01-01');
            INSERT INTO Zones (Id, OperationId, Name, CreatedAt)
            VALUES (1, 1, 'Existing zone', '2026-01-01');
            INSERT INTO Lots (Id, OperationId, Name, Description, CreatedAt)
            VALUES (1, 1, 'Unassigned lot', 'legacy description', '2026-01-01');
            INSERT INTO Images
                (Id, OperationId, ZoneId, LotId, FileName, FilePath, FileSize,
                 CapturedAt, Latitude, Longitude, ImportedAt, MetadataStatus)
            VALUES
                (1, 1, NULL, 1, 'legacy-unassigned.jpg', '/legacy/one.jpg', 10,
                 NULL, NULL, NULL, '2026-01-01', 'Pending'),
                (2, 1, NULL, NULL, 'unassigned.jpg', '/legacy/two.jpg', 20,
                 NULL, NULL, NULL, '2026-01-01', 'Pending'),
                (3, 1, 1, 1, 'legacy-zoned.jpg', '/legacy/three.jpg', 30,
                 NULL, NULL, NULL, '2026-01-01', 'Pending');
            """);

        await migrator.MigrateAsync();

        Assert.Equal(1, await db.Operations.CountAsync());
        Assert.Equal(1, await db.Zones.CountAsync());
        var lot = await db.Lots.SingleAsync(item => item.Id == 1);
        Assert.Equal("Unassigned lot", lot.Name);
        Assert.Equal("legacy description", lot.Description);
        Assert.Null(lot.ZoneId);
        Assert.Null(lot.BoundaryGeoJson);
        Assert.False(lot.IsDeleted);
        Assert.Null(lot.DeletedAt);

        var images = await db.Images.OrderBy(image => image.Id).ToArrayAsync();
        Assert.Equal(3, images.Length);
        Assert.Equal(1, images[0].LegacyLotId);
        Assert.Null(images[0].ZoneId);
        Assert.Null(images[1].LegacyLotId);
        Assert.Null(images[1].ZoneId);
        Assert.Equal(1, images[2].LegacyLotId);
        Assert.Equal(1, images[2].ZoneId);
        Assert.Empty(await db.LotImageSelections.ToListAsync());
    }

    [Fact]
    public async Task MigrationBackfillsOnlyUnambiguousLegacyImageLotLinks()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var firstZoneId = await fixture.CreateZoneAsync(operationId, "North");
        var secondZoneId = await fixture.CreateZoneAsync(operationId, "South");
        var matchingLotId = await fixture.CreateLotAsync(operationId, firstZoneId);
        var otherZoneLotId = await fixture.CreateLotAsync(operationId, secondZoneId);
        var unzonedLotId = await fixture.CreateLotAsync(operationId, zoneId: null);

        int preexistingImageId;
        int convertibleImageId;
        int[] excludedImageIds;
        await using (var db = fixture.CreateDbContext())
        {
            var preexistingImage = CreateLegacyImage(operationId, firstZoneId, matchingLotId);
            var convertibleImage = CreateLegacyImage(operationId, firstZoneId, matchingLotId);
            var differentZoneImage = CreateLegacyImage(operationId, secondZoneId, matchingLotId);
            var missingImageZone = CreateLegacyImage(operationId, null, matchingLotId);
            var missingLotZone = CreateLegacyImage(operationId, firstZoneId, unzonedLotId);
            var differentLotZone = CreateLegacyImage(operationId, firstZoneId, otherZoneLotId);
            var unassignedImage = CreateLegacyImage(operationId, firstZoneId, null);
            db.Images.AddRange(
                preexistingImage,
                convertibleImage,
                differentZoneImage,
                missingImageZone,
                missingLotZone,
                differentLotZone,
                unassignedImage);
            await db.SaveChangesAsync();

            preexistingImageId = preexistingImage.Id;
            convertibleImageId = convertibleImage.Id;
            excludedImageIds =
            [
                differentZoneImage.Id,
                missingImageZone.Id,
                missingLotZone.Id,
                differentLotZone.Id,
                unassignedImage.Id,
            ];

            db.LotImageSelections.Add(new LotImageSelection
            {
                LotId = matchingLotId,
                ImageId = preexistingImageId,
                OperationId = operationId,
                ZoneId = firstZoneId,
                State = LotImageSelectionState.ManualExcluded,
                UpdatedAt = DateTime.UtcNow.AddMinutes(-1),
            });
            await db.SaveChangesAsync();

            var migration = new Stage5LotsAndImageSelections();
            var backfillSql = Assert.Single(migration.UpOperations.OfType<SqlOperation>()).Sql;
            await db.Database.ExecuteSqlRawAsync(backfillSql);
        }

        await using var verify = fixture.CreateDbContext();
        var selections = await verify.LotImageSelections
            .OrderBy(selection => selection.ImageId)
            .ToArrayAsync();
        Assert.Equal(2, selections.Length);

        var preservedManualExclusion = Assert.Single(
            selections,
            selection => selection.ImageId == preexistingImageId);
        Assert.Equal(LotImageSelectionState.ManualExcluded, preservedManualExclusion.State);

        var converted = Assert.Single(
            selections,
            selection => selection.ImageId == convertibleImageId);
        Assert.Equal(matchingLotId, converted.LotId);
        Assert.Equal(operationId, converted.OperationId);
        Assert.Equal(firstZoneId, converted.ZoneId);
        Assert.Equal(LotImageSelectionState.ManualIncluded, converted.State);
        Assert.NotEqual(default, converted.UpdatedAt);
        Assert.DoesNotContain(
            selections,
            selection => excludedImageIds.Contains(selection.ImageId));
        Assert.Equal(7, await verify.Images.CountAsync());
    }

    [Fact]
    public async Task SelectionEndpointsEnforceSameZoneAndPreserveManualExclusion()
    {
        await using var fixture = await LotApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var firstZone = await fixture.CreateZoneAsync(operationId, "North");
        var secondZone = await fixture.CreateZoneAsync(operationId, "South");
        var lotId = await fixture.CreateLotAsync(operationId, firstZone);
        var imageId = await fixture.CreateImageAsync(operationId, firstZone);
        var otherZoneImageId = await fixture.CreateImageAsync(operationId, secondZone);

        var exclude = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{operationId}/lots/{lotId}/images/{imageId}/selection",
            new LotImageSelectionRequestDto("ManualExcluded"));
        Assert.Equal(HttpStatusCode.OK, exclude.StatusCode);

        var wrongZone = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{operationId}/lots/{lotId}/images/{otherZoneImageId}/selection",
            new LotImageSelectionRequestDto("ManualIncluded"));
        Assert.Equal(HttpStatusCode.Conflict, wrongZone.StatusCode);

        var selections = await fixture.Client.GetFromJsonAsync<LotImageSelectionResponseDto[]>(
            $"/api/operations/{operationId}/lots/{lotId}/images");
        Assert.NotNull(selections);
        var selection = Assert.Single(selections);
        Assert.Equal(imageId, selection.ImageId);
        Assert.Equal("ManualExcluded", selection.State);
    }

    private static GeoJsonPolygonDto CreatePolygon()
    {
        using var document = System.Text.Json.JsonDocument.Parse(
            """
            {
              "type": "Polygon",
              "coordinates": [[[10, 20], [11, 20], [11, 21], [10, 20]]]
            }
            """);
        var root = document.RootElement;
        return new GeoJsonPolygonDto(
            root.GetProperty("type").GetString(),
            root.GetProperty("coordinates").Clone());
    }

    private static Image CreateLegacyImage(int operationId, int? zoneId, int? lotId) =>
        new()
        {
            OperationId = operationId,
            ZoneId = zoneId,
            LegacyLotId = lotId,
            FileName = $"legacy-{Guid.NewGuid():N}.jpg",
            FilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.jpg"),
            FileSize = 1,
        };

    private sealed class LotApiFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly IHost _host;

        private LotApiFixture(
            SqliteConnection connection,
            DbContextOptions<AppDbContext> options,
            IHost host)
        {
            _connection = connection;
            _options = options;
            _host = host;
            Client = host.GetTestClient();
        }

        public HttpClient Client { get; }

        public static async Task<LotApiFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            await using (var db = new AppDbContext(options))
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
                        app.Use(async (context, next) =>
                        {
                            try
                            {
                                await next();
                            }
                            catch
                            {
                                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                            }
                        });
                        app.UseRouting();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapZoneEndpoints();
                            endpoints.MapLotEndpoints();
                        });
                    }))
                .StartAsync();

            return new LotApiFixture(connection, options, host);
        }

        public AppDbContext CreateDbContext() => new(_options);

        public async Task<int> CreateOperationAsync(string name = "Operation")
        {
            await using var db = CreateDbContext();
            var operation = new Operation { Name = name };
            db.Operations.Add(operation);
            await db.SaveChangesAsync();
            return operation.Id;
        }

        public async Task<int> CreateZoneAsync(int operationId, string name)
        {
            await using var db = CreateDbContext();
            var zone = new Zone { OperationId = operationId, Name = name };
            db.Zones.Add(zone);
            await db.SaveChangesAsync();
            return zone.Id;
        }

        public async Task<int> CreateLotAsync(
            int operationId,
            int? zoneId,
            GeoJsonPolygonDto? boundary = null)
        {
            await using var db = CreateDbContext();
            var lot = new Lot
            {
                OperationId = operationId,
                ZoneId = zoneId,
                Name = "Lot",
                Description = "Description",
                BoundaryGeoJson = boundary is null
                    ? null
                    : System.Text.Json.JsonSerializer.Serialize(
                        boundary,
                        new System.Text.Json.JsonSerializerOptions(
                            System.Text.Json.JsonSerializerDefaults.Web)),
            };
            db.Lots.Add(lot);
            await db.SaveChangesAsync();
            return lot.Id;
        }

        public async Task<int> CreateImageAsync(int operationId, int? zoneId)
        {
            await using var db = CreateDbContext();
            var image = new Image
            {
                OperationId = operationId,
                ZoneId = zoneId,
                FileName = $"image-{Guid.NewGuid():N}.jpg",
                FilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.jpg"),
                FileSize = 1,
            };
            db.Images.Add(image);
            await db.SaveChangesAsync();
            return image.Id;
        }

        public async Task<int[]> CreateImagesWithSelectionsAsync(
            int operationId,
            int zoneId,
            int lotId,
            string filePath)
        {
            await using var db = CreateDbContext();
            var images = Enumerable.Range(0, 3).Select(index => new Image
            {
                OperationId = operationId,
                ZoneId = zoneId,
                FileName = $"image-{index}.jpg",
                FilePath = filePath,
                FileSize = 1,
            }).ToArray();
            db.Images.AddRange(images);
            await db.SaveChangesAsync();

            var states = new[]
            {
                LotImageSelectionState.Automatic,
                LotImageSelectionState.ManualIncluded,
                LotImageSelectionState.ManualExcluded,
            };
            for (var index = 0; index < images.Length; index++)
            {
                db.LotImageSelections.Add(new LotImageSelection
                {
                    LotId = lotId,
                    ImageId = images[index].Id,
                    OperationId = operationId,
                    ZoneId = zoneId,
                    State = states[index],
                    UpdatedAt = DateTime.UtcNow.AddMinutes(-index),
                });
            }

            await db.SaveChangesAsync();
            return images.Select(image => image.Id).ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _host.StopAsync();
            _host.Dispose();
            await _connection.DisposeAsync();
        }
    }
}
