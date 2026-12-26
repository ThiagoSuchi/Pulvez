using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Pulvez.Api.Data;

public static class DatabaseInitializer
{
    public static async Task ApplyMigrationsAsync(
        AppDbContext db,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await db.Database.MigrateAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception, "Failed to apply pending SQLite migrations during startup.");
            throw;
        }
    }
}
