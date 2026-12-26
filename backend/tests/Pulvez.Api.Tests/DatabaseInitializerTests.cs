using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Logging;

namespace Pulvez.Api.Tests;

public sealed class DatabaseInitializerTests
{
    [Fact]
    public async Task AppliesEveryMigrationAndCreatesQueryableTablesForANewDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var databasePath = Path.Combine(testDirectory, "new-database.db");

        try
        {
            await using var db = CreateDbContext(databasePath);
            await DatabaseInitializer.ApplyMigrationsAsync(db, NullLogger.Instance);

            var expectedMigrations = db.Database.GetMigrations();
            var appliedMigrations = await db.Database.GetAppliedMigrationsAsync();
            Assert.Equal(expectedMigrations, appliedMigrations);

            db.Operations.Add(new Operation { Name = "Migration test operation" });
            await db.SaveChangesAsync();
            Assert.Equal("Migration test operation", await db.Operations
                .Select(operation => operation.Name)
                .SingleAsync());
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ReapplyingMigrationsPreservesExistingData()
    {
        var testDirectory = CreateTestDirectory();
        var databasePath = Path.Combine(testDirectory, "existing-database.db");

        try
        {
            await using (var db = CreateDbContext(databasePath))
            {
                await DatabaseInitializer.ApplyMigrationsAsync(db, NullLogger.Instance);
                db.Operations.Add(new Operation { Name = "Keep this operation" });
                await db.SaveChangesAsync();
            }

            await using (var db = CreateDbContext(databasePath))
            {
                await DatabaseInitializer.ApplyMigrationsAsync(db, NullLogger.Instance);
                Assert.Equal(
                    "Keep this operation",
                    await db.Operations.Select(operation => operation.Name).SingleAsync());
            }
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task MigrationFailureIsLoggedAndPropagated()
    {
        var testDirectory = CreateTestDirectory();
        var databasePath = Path.Combine(testDirectory, "database-is-a-directory");
        var logDirectory = Path.Combine(testDirectory, "logs");
        Directory.CreateDirectory(databasePath);

        try
        {
            using var loggerProvider = new LocalFileLoggerProvider(logDirectory);
            var logger = loggerProvider.CreateLogger("Pulvez.Api.Tests.DatabaseInitializer");
            await using var db = CreateDbContext(databasePath);

            await Assert.ThrowsAsync<SqliteException>(
                () => DatabaseInitializer.ApplyMigrationsAsync(db, logger));

            var logFile = Assert.Single(Directory.GetFiles(logDirectory, "pulvez-*.log"));
            var logContents = await File.ReadAllTextAsync(logFile);
            Assert.Contains("Failed to apply pending SQLite migrations during startup.", logContents);
            Assert.Contains("SQLite Error", logContents);
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    private static AppDbContext CreateDbContext(string databasePath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        return new AppDbContext(options);
    }

    private static string CreateTestDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"pulvez-database-initializer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
