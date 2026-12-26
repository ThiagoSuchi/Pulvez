using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pulvez.Api.Contracts.Lots;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Endpoints;

namespace Pulvez.Api.Tests;

public sealed class Stage5MigrationIntegrationTests
{
    private const string InitialMigration = "20261224203233_InitialCreate";
    private const int OperationId = 1;
    private const int FirstZoneId = 1;
    private const int SecondZoneId = 2;
    private const int FirstLotId = 1;
    private const int SecondLotId = 2;

    [Fact]
    public async Task AppliesStage5MigrationsToLegacySqliteAndPreservesDataAndSchema()
    {
        await using var fixture = await MigrationFixture.CreateAsync();
        await using var db = fixture.CreateDbContext();

        Assert.Equal(1L, await fixture.ExecuteScalarAsync("PRAGMA foreign_keys;"));

        var migrations = await fixture.ReadColumnAsync(
            """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId;""",
            columnOrdinal: 0);
        Assert.Equal(
            new[]
            {
                InitialMigration,
                "20261224234803_Stage5LotsAndImageSelections",
                "20261225000100_LotImageSelectionGuards",
            },
            migrations);

        Assert.Equal(1, await db.Operations.CountAsync());
        Assert.Equal(2, await db.Zones.CountAsync());
        var lots = await db.Lots.OrderBy(lot => lot.Id).ToArrayAsync();
        Assert.Equal(2, lots.Length);
        Assert.Equal(new[] { "Legacy North", "Legacy South" }, lots.Select(lot => lot.Name));
        Assert.All(lots, lot =>
        {
            Assert.Null(lot.ZoneId);
            Assert.Null(lot.BoundaryGeoJson);
            Assert.False(lot.IsDeleted);
            Assert.Null(lot.DeletedAt);
        });

        var images = await db.Images.OrderBy(image => image.Id).ToArrayAsync();
        Assert.Equal(6, images.Length);
        Assert.Equal(new int?[] { FirstLotId, SecondLotId, null, FirstLotId, null, null },
            images.Select(image => image.LegacyLotId));
        Assert.Equal(
            new int?[] { FirstZoneId, SecondZoneId, FirstZoneId, null, SecondZoneId, FirstZoneId },
            images.Select(image => image.ZoneId));
        Assert.Empty(await db.LotImageSelections.ToListAsync());
        Assert.All(fixture.ImagePaths, path => Assert.True(File.Exists(path)));

        var lotColumns = await fixture.ReadColumnAsync(
            """PRAGMA table_info("Lots");""",
            columnOrdinal: 1);
        Assert.Contains("ZoneId", lotColumns);
        Assert.Contains("BoundaryGeoJson", lotColumns);
        Assert.Contains("IsDeleted", lotColumns);
        Assert.Contains("DeletedAt", lotColumns);

        var selectionIndexes = await fixture.ReadColumnAsync(
            """PRAGMA index_list("LotImageSelections");""",
            columnOrdinal: 1);
        Assert.Contains("IX_LotImageSelections_LotId_State_ImageId", selectionIndexes);
        Assert.Contains("IX_LotImageSelections_ImageId_State_LotId", selectionIndexes);
        Assert.Contains("IX_LotImageSelections_ZoneId_OperationId", selectionIndexes);

        var selectionForeignKeys = await fixture.ReadColumnAsync(
            """PRAGMA foreign_key_list("LotImageSelections");""",
            columnOrdinal: 2);
        Assert.Contains("Images", selectionForeignKeys);
        Assert.Contains("Lots", selectionForeignKeys);
        Assert.Contains("Zones", selectionForeignKeys);
        Assert.Equal(6L, await fixture.ExecuteScalarAsync(
            """SELECT COUNT(*) FROM pragma_foreign_key_list('LotImageSelections');"""));

        var triggerNames = await fixture.ReadColumnAsync(
            """
            SELECT name
            FROM sqlite_master
            WHERE type = 'trigger'
            ORDER BY name;
            """,
            columnOrdinal: 0);
        Assert.Equal(
            [
                "TR_Images_ZoneChangeWithSelections",
                "TR_LotImageSelections_SameZone_Insert",
                "TR_LotImageSelections_SameZone_Update",
                "TR_Lots_ZoneChangeWithSelections",
            ],
            triggerNames);

        Assert.Empty(await fixture.ReadColumnAsync("PRAGMA foreign_key_check;", columnOrdinal: 0));
        Assert.Equal(
            new[] { "ok" },
            await fixture.ReadColumnAsync("PRAGMA integrity_check;", columnOrdinal: 0));
    }

    [Fact]
    public async Task SqliteTriggersAndForeignKeysRejectInvalidSelectionAndZoneChanges()
    {
        await using var fixture = await MigrationFixture.CreateAsync();
        await using var db = fixture.CreateDbContext();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE Lots SET ZoneId = {FirstZoneId} WHERE Id = {FirstLotId};");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE Lots SET ZoneId = {SecondZoneId} WHERE Id = {SecondLotId};");

        var otherOperation = new Operation { Name = "Other operation" };
        var otherZone = new Zone { Name = "Other zone", Operation = otherOperation };
        var otherImage = new Image
        {
            Operation = otherOperation,
            Zone = otherZone,
            FileName = "other-operation.jpg",
            FilePath = Path.Combine(Path.GetTempPath(), "other-operation.jpg"),
            FileSize = 1,
        };
        db.Operations.Add(otherOperation);
        db.Zones.Add(otherZone);
        db.Images.Add(otherImage);
        await db.SaveChangesAsync();

        var matchingImage = await db.Images.SingleAsync(image => image.Id == 1);
        db.LotImageSelections.Add(new LotImageSelection
        {
            LotId = FirstLotId,
            ImageId = matchingImage.Id,
            OperationId = OperationId,
            ZoneId = FirstZoneId,
            State = LotImageSelectionState.Automatic,
            UpdatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<SqliteException>(async () =>
            await InsertSelectionAsync(
                db,
                FirstLotId,
                imageId: 2,
                OperationId,
                FirstZoneId));
        await Assert.ThrowsAsync<SqliteException>(async () =>
            await InsertSelectionAsync(
                db,
                FirstLotId,
                otherImage.Id,
                OperationId,
                FirstZoneId));
        await Assert.ThrowsAsync<SqliteException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Lots SET ZoneId = {SecondZoneId} WHERE Id = {FirstLotId};"));
        await Assert.ThrowsAsync<SqliteException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Images SET ZoneId = {SecondZoneId} WHERE Id = {matchingImage.Id};"));

        Assert.Equal(1L, await fixture.ExecuteScalarAsync("PRAGMA foreign_keys;"));
        Assert.Equal(1, await db.LotImageSelections.CountAsync());
        Assert.Equal(FirstZoneId, (await db.Lots.SingleAsync(lot => lot.Id == FirstLotId)).ZoneId);
        Assert.Equal(FirstZoneId, (await db.Images.SingleAsync(image => image.Id == matchingImage.Id)).ZoneId);
        Assert.Empty(await fixture.ReadColumnAsync("PRAGMA foreign_key_check;", columnOrdinal: 0));
    }

    [Fact]
    public async Task SoftDeleteAndRestoreOnMigratedDatabasePreserveSelectionsImagesAndFiles()
    {
        await using var fixture = await MigrationFixture.CreateAsync();
        await using (var db = fixture.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Lots SET ZoneId = {FirstZoneId} WHERE Id = {FirstLotId};");

            var states = new[]
            {
                LotImageSelectionState.Automatic,
                LotImageSelectionState.ManualIncluded,
                LotImageSelectionState.ManualExcluded,
            };
            var imageIds = new[] { 1, 3, 6 };
            for (var index = 0; index < imageIds.Length; index++)
            {
                db.LotImageSelections.Add(new LotImageSelection
                {
                    LotId = FirstLotId,
                    ImageId = imageIds[index],
                    OperationId = OperationId,
                    ZoneId = FirstZoneId,
                    State = states[index],
                    UpdatedAt = DateTime.UtcNow.AddMinutes(-index),
                });
            }

            await db.SaveChangesAsync();
        }

        var host = await fixture.StartApiAsync();
        try
        {
            using var client = host.GetTestClient();
            var beforeDelete = Snapshot(await ReadSelectionsAsync(fixture));

            var delete = await client.DeleteAsync(
                $"/api/operations/{OperationId}/lots/{FirstLotId}");
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

            var activeLots = await client.GetFromJsonAsync<LotResponseDto[]>(
                $"/api/operations/{OperationId}/lots");
            Assert.NotNull(activeLots);
            Assert.DoesNotContain(activeLots, lot => lot.Id == FirstLotId);

            var trash = await client.GetFromJsonAsync<LotResponseDto[]>(
                $"/api/operations/{OperationId}/lots/deleted");
            Assert.NotNull(trash);
            Assert.Contains(trash, lot => lot.Id == FirstLotId && lot.IsDeleted);

            var newSelection = await client.PutAsJsonAsync(
                $"/api/operations/{OperationId}/lots/{FirstLotId}/images/3/selection",
                new LotImageSelectionRequestDto("ManualIncluded"));
            Assert.Equal(HttpStatusCode.NotFound, newSelection.StatusCode);

            await using (var db = fixture.CreateDbContext())
            {
                var deletedLot = await db.Lots.SingleAsync(lot => lot.Id == FirstLotId);
                Assert.True(deletedLot.IsDeleted);
                Assert.NotNull(deletedLot.DeletedAt);
                Assert.Equal(6, await db.Images.CountAsync());
                Assert.Equal(beforeDelete, Snapshot(await ReadSelectionsAsync(fixture)));
            }
            Assert.All(fixture.ImagePaths, path => Assert.True(File.Exists(path)));

            var restore = await client.PostAsync(
                $"/api/operations/{OperationId}/lots/{FirstLotId}/restore",
                content: null);
            Assert.Equal(HttpStatusCode.OK, restore.StatusCode);

            await using (var db = fixture.CreateDbContext())
            {
                var restoredLot = await db.Lots.SingleAsync(lot => lot.Id == FirstLotId);
                Assert.False(restoredLot.IsDeleted);
                Assert.Null(restoredLot.DeletedAt);
                Assert.Equal(FirstZoneId, restoredLot.ZoneId);
                Assert.Equal(beforeDelete, Snapshot(await ReadSelectionsAsync(fixture)));
                Assert.Equal(6, await db.Images.CountAsync());
            }
            Assert.All(fixture.ImagePaths, path => Assert.True(File.Exists(path)));
        }
        finally
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    private static async Task<int> InsertSelectionAsync(
        AppDbContext db,
        int lotId,
        int imageId,
        int operationId,
        int zoneId)
    {
        return await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO LotImageSelections
                (LotId, ImageId, OperationId, ZoneId, State, UpdatedAt)
            VALUES
                ({lotId}, {imageId}, {operationId}, {zoneId}, 'ManualIncluded', {DateTime.UtcNow});
            """);
    }

    private static async Task<LotImageSelection[]> ReadSelectionsAsync(MigrationFixture fixture)
    {
        await using var db = fixture.CreateDbContext();
        return await db.LotImageSelections
            .OrderBy(selection => selection.ImageId)
            .ToArrayAsync();
    }

    private static (int LotId, int ImageId, int OperationId, int ZoneId,
        LotImageSelectionState State, DateTime UpdatedAt)[] Snapshot(
            IEnumerable<LotImageSelection> selections) =>
        selections
            .Select(selection => (
                selection.LotId,
                selection.ImageId,
                selection.OperationId,
                selection.ZoneId,
                selection.State,
                selection.UpdatedAt))
            .ToArray();

    private sealed class MigrationFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;

        private MigrationFixture(
            SqliteConnection connection,
            DbContextOptions<AppDbContext> options,
            string[] imagePaths)
        {
            _connection = connection;
            _options = options;
            ImagePaths = imagePaths;
        }

        public string[] ImagePaths { get; }

        public AppDbContext CreateDbContext() => new(_options);

        public static async Task<MigrationFixture> CreateAsync()
        {
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = ":memory:",
                    ForeignKeys = true,
                }.ToString());
            await connection.OpenAsync();

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var imagePaths = Enumerable.Range(1, 6)
                .Select(index => Path.Combine(
                    Path.GetTempPath(),
                    $"pulvez-stage5-migration-{Guid.NewGuid():N}-{index}.jpg"))
                .ToArray();

            try
            {
                await using var db = new AppDbContext(options);
                await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
                Assert.Equal(1L, await ReadScalarAsync(connection, "PRAGMA foreign_keys;"));
                await db.GetService<IMigrator>().MigrateAsync(InitialMigration);

                foreach (var path in imagePaths)
                {
                    await File.WriteAllTextAsync(path, "temporary migration test image");
                }

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO Operations (Id, Name, Description, CreatedAt, UpdatedAt)
                    VALUES (1, 'Legacy operation', NULL, '2026-01-01', '2026-01-01');
                    INSERT INTO Zones (Id, OperationId, Name, CreatedAt)
                    VALUES
                        (1, 1, 'Legacy North', '2026-01-01'),
                        (2, 1, 'Legacy South', '2026-01-01');
                    INSERT INTO Lots (Id, OperationId, Name, Description, CreatedAt)
                    VALUES
                        (1, 1, 'Legacy North', 'Lot one', '2026-01-01'),
                        (2, 1, 'Legacy South', 'Lot two', '2026-01-01');
                    """);

                for (var index = 0; index < imagePaths.Length; index++)
                {
                    var imageId = index + 1;
                    var zoneId = imageId switch
                    {
                        1 or 3 or 6 => FirstZoneId,
                        2 or 5 => SecondZoneId,
                        _ => (int?)null,
                    };
                    var legacyLotId = imageId switch
                    {
                        1 or 4 => FirstLotId,
                        2 => SecondLotId,
                        _ => (int?)null,
                    };

                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        INSERT INTO Images
                            (Id, OperationId, ZoneId, LotId, FileName, FilePath, FileSize,
                             CapturedAt, Latitude, Longitude, ImportedAt, MetadataStatus)
                        VALUES
                            ({imageId}, {OperationId}, {zoneId}, {legacyLotId},
                             {"legacy-" + imageId + ".jpg"}, {imagePaths[index]}, {64L},
                             NULL, NULL, NULL, {new DateTime(2026, 1, 1)}, {"Pending"});
                        """);
                }

                await db.GetService<IMigrator>().MigrateAsync();
                return new MigrationFixture(connection, options, imagePaths);
            }
            catch
            {
                await connection.DisposeAsync();
                foreach (var path in imagePaths)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }

                throw;
            }
        }

        public async Task<long> ExecuteScalarAsync(string sql) =>
            await ReadScalarAsync(_connection, sql);

        public async Task<List<string>> ReadColumnAsync(string sql, int columnOrdinal)
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            var values = new List<string>();
            while (await reader.ReadAsync())
            {
                values.Add(reader.GetString(columnOrdinal));
            }

            return values;
        }

        public async Task<IHost> StartApiAsync() =>
            await new HostBuilder()
                .ConfigureWebHost(webHost => webHost
                    .UseTestServer()
                    .ConfigureServices(services =>
                    {
                        services.AddRouting();
                        services.AddDbContext<AppDbContext>(
                            serviceOptions => serviceOptions.UseSqlite(_connection));
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseEndpoints(endpoints => endpoints.MapLotEndpoints());
                    }))
                .StartAsync();

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
            foreach (var path in ImagePaths)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    private static async Task<long> ReadScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
