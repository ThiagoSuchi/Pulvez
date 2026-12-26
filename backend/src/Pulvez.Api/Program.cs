using Pulvez.Api.Data;
using Pulvez.Api.Endpoints;
using Pulvez.Api.Services;
using Pulvez.Api.Configuration;
using Pulvez.Api.Logging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(
    "appsettings.Local.json",
    optional: true,
    reloadOnChange: false);
var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
if (string.IsNullOrWhiteSpace(localAppData))
{
    localAppData = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".local",
        "share");
}
builder.Logging.AddProvider(
    new LocalFileLoggerProvider(Path.Combine(localAppData, "Pulvez", "Logs")));

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("A connection string named 'DefaultConnection' is required.");

builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
builder.Services.AddScoped<OperationDeletionService>();
builder.Services.Configure<ImageImportOptions>(
    builder.Configuration.GetSection(ImageImportOptions.SectionName));
builder.Services.Configure<DesktopBridgeOptions>(
    builder.Configuration.GetSection(DesktopBridgeOptions.SectionName));
builder.Services.Configure<ExifToolOptions>(
    builder.Configuration.GetSection(ExifToolOptions.SectionName));
builder.Services.Configure<ImageThumbnailOptions>(options =>
{
    options.CacheDirectory = Path.Combine(
        localAppData,
        "Pulvez",
        "Cache",
        "Thumbnails");
});
builder.Services.AddScoped<ImageImportService>();
builder.Services.AddSingleton<ImageImportSelectionStore>();
builder.Services.AddSingleton<DesktopImageSelectionService>();
builder.Services.AddScoped<IExifMetadataReader, ExifToolMetadataReader>();
builder.Services.AddSingleton<IImageThumbnailProcessor, SkiaImageThumbnailProcessor>();
builder.Services.AddSingleton<ImageThumbnailService>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await DatabaseInitializer.ApplyMigrationsAsync(db, app.Logger);
}

app.UseExceptionHandler(errorHandler => errorHandler.Run(async context =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    app.Logger.LogError(
        exception,
        "Unhandled exception processing {Method} {Path}",
        context.Request.Method,
        context.Request.Path);

    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { title = "Erro interno do servidor." });
}));

var frontendIndex = Path.Combine(app.Environment.WebRootPath!, "index.html");
if (File.Exists(frontendIndex))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.MapGet("/api/health", async (AppDbContext db, CancellationToken cancellationToken) =>
{
    await db.Database.OpenConnectionAsync(cancellationToken);
    await db.Database.CloseConnectionAsync();

    return Results.Ok(new { status = "ok", database = "connected" });
});

app.MapOperationEndpoints();
app.MapZoneEndpoints();
app.MapLotEndpoints();
app.MapDesktopImageSelectionEndpoints();
app.MapImageImportEndpoints();

if (File.Exists(frontendIndex))
{
    app.MapFallback(async context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = "text/html";
        await context.Response.SendFileAsync(frontendIndex);
    });
}

app.Run();
