using Pulvez.Api.Data;
using Pulvez.Api.Endpoints;
using Pulvez.Api.Services;
using Pulvez.Api.Configuration;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(
    "appsettings.Local.json",
    optional: true,
    reloadOnChange: false);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("A connection string named 'DefaultConnection' is required.");

builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
builder.Services.AddScoped<OperationDeletionService>();
builder.Services.Configure<ImageImportOptions>(
    builder.Configuration.GetSection(ImageImportOptions.SectionName));
builder.Services.AddScoped<ImageImportService>();

var app = builder.Build();

app.MapGet("/api/health", async (AppDbContext db, CancellationToken cancellationToken) =>
{
    await db.Database.OpenConnectionAsync(cancellationToken);
    await db.Database.CloseConnectionAsync();

    return Results.Ok(new { status = "ok", database = "connected" });
});

app.MapOperationEndpoints();
app.MapZoneEndpoints();
app.MapLotEndpoints();
app.MapImageImportEndpoints();

app.Run();
