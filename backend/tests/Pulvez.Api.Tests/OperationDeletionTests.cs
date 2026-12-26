using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Services;

namespace Pulvez.Api.Tests;

public sealed class OperationDeletionTests
{
    [Fact]
    public async Task DeleteOperationWithoutDependencies()
    {
        await using var database = await TestDatabase.CreateAsync();
        int operationId;

        await using (var seedContext = database.CreateContext())
        {
            var operation = new Operation { Name = "Operation" };
            seedContext.Operations.Add(operation);
            await seedContext.SaveChangesAsync();
            operationId = operation.Id;
        }

        await using var db = database.CreateContext();
        var service = new OperationDeletionService(db);
        Assert.True(await service.DeleteAsync(operationId, CancellationToken.None));
        Assert.False(await db.Operations.AnyAsync(item => item.Id == operationId));
    }

    [Fact]
    public async Task DeleteOperationWithUnassignedImages()
    {
        await using var database = await TestDatabase.CreateAsync();
        var operationId = await database.SeedOperationWithImageAsync(assignZone: false, assignLot: false);

        await using var db = database.CreateContext();
        var service = new OperationDeletionService(db);
        Assert.True(await service.DeleteAsync(operationId, CancellationToken.None));

        await AssertOperationDataWasDeletedAsync(database, operationId);
    }

    [Fact]
    public async Task DeleteOperationWithImagesAssignedToZoneAndLot()
    {
        await using var database = await TestDatabase.CreateAsync();
        var operationId = await database.SeedOperationWithImageAsync(assignZone: true, assignLot: true);
        await using var db = database.CreateContext();
        var service = new OperationDeletionService(db);
        Assert.True(await service.DeleteAsync(operationId, CancellationToken.None));

        await AssertOperationDataWasDeletedAsync(database, operationId);
    }

    [Fact]
    public async Task CannotDeleteZoneReferencedByImage()
    {
        await using var database = await TestDatabase.CreateAsync();
        var operationId = await database.SeedOperationWithImageAsync(assignZone: true, assignLot: false);
        int zoneId;

        await using (var db = database.CreateContext())
        {
            zoneId = await db.Zones.Where(zone => zone.OperationId == operationId)
                .Select(zone => zone.Id)
                .SingleAsync();
            db.Zones.Remove(await db.Zones.SingleAsync(zone => zone.Id == zoneId));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task CannotDeleteLotReferencedByImage()
    {
        await using var database = await TestDatabase.CreateAsync();
        var operationId = await database.SeedOperationWithImageAsync(assignZone: false, assignLot: true);

        await using (var db = database.CreateContext())
        {
            var lot = await db.Lots.SingleAsync(item => item.OperationId == operationId);
            db.Lots.Remove(lot);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task CannotAssignImageToZoneFromAnotherOperation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var ids = await database.SeedTwoOperationsAsync();

        await using var db = database.CreateContext();
        db.Images.Add(CreateImage(ids.FirstOperationId, zoneId: ids.SecondZoneId));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task CannotAssignImageToLotFromAnotherOperation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var ids = await database.SeedTwoOperationsAsync();

        await using var db = database.CreateContext();
        db.Images.Add(CreateImage(ids.FirstOperationId, lotId: ids.SecondLotId));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    private static Image CreateImage(int operationId, int? zoneId = null, int? lotId = null) =>
        new()
        {
            OperationId = operationId,
            ZoneId = zoneId,
            LegacyLotId = lotId,
            FileName = "image.jpg",
            FilePath = "C:/photos/image.jpg",
            FileSize = 1,
        };

    private static async Task AssertOperationDataWasDeletedAsync(TestDatabase database, int operationId)
    {
        await using var db = database.CreateContext();
        Assert.False(await db.Operations.AnyAsync(operation => operation.Id == operationId));
        Assert.False(await db.Zones.AnyAsync(zone => zone.OperationId == operationId));
        Assert.False(await db.Lots.AnyAsync(lot => lot.OperationId == operationId));
        Assert.False(await db.Images.AnyAsync(image => image.OperationId == operationId));
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        private DbContextOptions<AppDbContext> _options = null!;

        public static async Task<TestDatabase> CreateAsync()
        {
            var database = new TestDatabase();
            database._options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={database._path};Foreign Keys=True")
                .Options;

            await using var db = database.CreateContext();
            await db.Database.EnsureCreatedAsync();
            return database;
        }

        public AppDbContext CreateContext() => new(_options);

        public async Task<int> SeedOperationWithImageAsync(bool assignZone, bool assignLot)
        {
            await using var db = CreateContext();
            var operation = new Operation { Name = "Operation" };
            db.Operations.Add(operation);
            await db.SaveChangesAsync();

            int? zoneId = null;
            if (assignZone)
            {
                var zone = new Zone { OperationId = operation.Id, Name = "Zone" };
                db.Zones.Add(zone);
                await db.SaveChangesAsync();
                zoneId = zone.Id;
            }

            int? lotId = null;
            if (assignLot)
            {
                var lot = new Lot { OperationId = operation.Id, Name = "Lot" };
                db.Lots.Add(lot);
                await db.SaveChangesAsync();
                lotId = lot.Id;
            }

            db.Images.Add(CreateImage(operation.Id, zoneId, lotId));
            await db.SaveChangesAsync();
            return operation.Id;
        }

        public async Task<(int FirstOperationId, int SecondZoneId, int SecondLotId)> SeedTwoOperationsAsync()
        {
            await using var db = CreateContext();
            var firstOperation = new Operation { Name = "First" };
            var secondOperation = new Operation { Name = "Second" };
            db.Operations.AddRange(firstOperation, secondOperation);
            await db.SaveChangesAsync();

            var secondZone = new Zone { OperationId = secondOperation.Id, Name = "Zone" };
            var secondLot = new Lot { OperationId = secondOperation.Id, Name = "Lot" };
            db.AddRange(secondZone, secondLot);
            await db.SaveChangesAsync();

            return (firstOperation.Id, secondZone.Id, secondLot.Id);
        }

        public ValueTask DisposeAsync()
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }

            return ValueTask.CompletedTask;
        }
    }
}
