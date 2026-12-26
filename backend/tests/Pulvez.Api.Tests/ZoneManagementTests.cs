using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Endpoints;

namespace Pulvez.Api.Tests;

public sealed class ZoneManagementTests
{
    [Fact]
    public async Task CreatesListsUpdatesAndDeletesZoneWithinOperation()
    {
        await using var fixture = await ZoneApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();

        var createResponse = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{operationId}/zones",
            new { name = "  Região Norte  " });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<ZoneResponse>();
        Assert.NotNull(created);
        Assert.Equal(operationId, created.OperationId);
        Assert.Equal("Região Norte", created.Name);

        var list = await fixture.Client.GetFromJsonAsync<ZoneResponse[]>(
            $"/api/operations/{operationId}/zones");
        Assert.NotNull(list);
        Assert.Single(list);
        Assert.Equal(created.Id, list[0].Id);

        var updateResponse = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{operationId}/zones/{created.Id}",
            new { name = "Região Sul" });
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await updateResponse.Content.ReadFromJsonAsync<ZoneResponse>();
        Assert.NotNull(updated);
        Assert.Equal("Região Sul", updated.Name);

        var detail = await fixture.Client.GetFromJsonAsync<ZoneResponse>(
            $"/api/operations/{operationId}/zones/{created.Id}");
        Assert.NotNull(detail);
        Assert.Equal(updated.Name, detail.Name);

        var deleteResponse = await fixture.Client.DeleteAsync(
            $"/api/operations/{operationId}/zones/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
    }

    [Fact]
    public async Task ValidatesNamesAndScopesZoneOperationsToParent()
    {
        await using var fixture = await ZoneApiFixture.CreateAsync();
        var firstOperationId = await fixture.CreateOperationAsync("First");
        var secondOperationId = await fixture.CreateOperationAsync("Second");
        var zoneId = await fixture.CreateZoneAsync(firstOperationId, "North");

        var emptyNameResponse = await fixture.Client.PostAsJsonAsync(
            $"/api/operations/{firstOperationId}/zones",
            new { name = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, emptyNameResponse.StatusCode);

        var missingOperationResponse = await fixture.Client.PostAsJsonAsync(
            "/api/operations/9999/zones",
            new { name = "Zone" });
        Assert.Equal(HttpStatusCode.NotFound, missingOperationResponse.StatusCode);
        var missingOperationList = await fixture.Client.GetAsync("/api/operations/9999/zones");
        Assert.Equal(HttpStatusCode.NotFound, missingOperationList.StatusCode);

        var wrongParentGet = await fixture.Client.GetAsync(
            $"/api/operations/{secondOperationId}/zones/{zoneId}");
        var wrongParentUpdate = await fixture.Client.PutAsJsonAsync(
            $"/api/operations/{secondOperationId}/zones/{zoneId}",
            new { name = "Renamed" });
        var wrongParentDelete = await fixture.Client.DeleteAsync(
            $"/api/operations/{secondOperationId}/zones/{zoneId}");

        Assert.Equal(HttpStatusCode.NotFound, wrongParentGet.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongParentUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongParentDelete.StatusCode);

        await using var db = fixture.CreateDbContext();
        var zone = await db.Zones.SingleAsync(item => item.Id == zoneId);
        Assert.Equal(firstOperationId, zone.OperationId);
        Assert.Equal("North", zone.Name);
    }

    [Fact]
    public async Task CannotDeleteZoneWithImagesAndReturnsConflict()
    {
        await using var fixture = await ZoneApiFixture.CreateAsync();
        var operationId = await fixture.CreateOperationAsync();
        var zoneId = await fixture.CreateZoneAsync(operationId, "North");
        await fixture.CreateImageAsync(operationId, zoneId);

        var response = await fixture.Client.DeleteAsync(
            $"/api/operations/{operationId}/zones/{zoneId}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.True(await db.Zones.AnyAsync(zone => zone.Id == zoneId));
        Assert.True(await db.Images.AnyAsync(image => image.ZoneId == zoneId));
    }

    private sealed record ZoneResponse(int Id, int OperationId, string Name, DateTime CreatedAt);

    private sealed class ZoneApiFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly IHost _host;

        private ZoneApiFixture(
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

        public static async Task<ZoneApiFixture> CreateAsync()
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
                        app.UseRouting();
                        app.UseEndpoints(endpoints => endpoints.MapZoneEndpoints());
                    }))
                .StartAsync();

            return new ZoneApiFixture(connection, options, host);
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

        public async Task CreateImageAsync(int operationId, int zoneId)
        {
            await using var db = CreateDbContext();
            db.Images.Add(new Image
            {
                OperationId = operationId,
                ZoneId = zoneId,
                FileName = "image.jpg",
                FilePath = "C:/photos/image.jpg",
                FileSize = 1,
            });
            await db.SaveChangesAsync();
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
