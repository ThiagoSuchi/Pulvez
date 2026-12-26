using Microsoft.Extensions.Logging;
using Pulvez.Api.Logging;

namespace Pulvez.Api.Tests;

public sealed class LocalFileLoggerProviderTests
{
    [Fact]
    public void WritesErrorsAndExceptionDetailsToDailyLog()
    {
        var logDirectory = Path.Combine(Path.GetTempPath(), $"Pulvez-logs-{Guid.NewGuid():N}");
        var exception = new InvalidOperationException("no such table: Operations");

        try
        {
            using (var provider = new LocalFileLoggerProvider(logDirectory))
            {
                var logger = provider.CreateLogger("Pulvez.Api.Tests");
                logger.LogError(exception, "Loading operations failed");
            }

            var logFile = Assert.Single(Directory.GetFiles(logDirectory, "pulvez-*.log"));
            var contents = File.ReadAllText(logFile);
            Assert.Contains("Loading operations failed", contents);
            Assert.Contains("no such table: Operations", contents);
        }
        finally
        {
            if (Directory.Exists(logDirectory))
            {
                Directory.Delete(logDirectory, recursive: true);
            }
        }
    }
}
