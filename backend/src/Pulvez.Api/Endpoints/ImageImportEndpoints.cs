using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Contracts.Images;
using Pulvez.Api.Data;
using Pulvez.Api.Services;

namespace Pulvez.Api.Endpoints;

public static class ImageImportEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapImageImportEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
            "/api/operations/{operationId:int}/images/import",
            ImportAsync);
        return endpoints;
    }

    private static async Task<IResult> ImportAsync(
        int operationId,
        ImageImportRequestDto? request,
        AppDbContext db,
        ImageImportService importer,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!await db.Operations.AnyAsync(
                operation => operation.Id == operationId,
                cancellationToken))
        {
            return Results.NotFound();
        }

        if (request?.ZoneId is int zoneId &&
            !await db.Zones.AnyAsync(
                zone => zone.Id == zoneId && zone.OperationId == operationId,
                cancellationToken))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["zoneId"] = ["A zona informada não pertence a esta operação."],
            });
        }

        var pathError = importer.ValidateDirectory(request?.DirectoryPath, out var directoryPath);
        if (pathError is not null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["directoryPath"] = [pathError],
            });
        }

        long found;
        try
        {
            found = importer.CountFiles(directoryPath);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Não foi possível ler a pasta",
                detail: "Verifique as permissões da pasta e tente novamente.");
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/x-ndjson; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";

        await importer.ImportAsync(
            operationId,
            request!.ZoneId,
            directoryPath,
            found,
            async progress =>
            {
                await context.Response.WriteAsync(
                    JsonSerializer.Serialize(progress, JsonOptions),
                    cancellationToken);
                await context.Response.WriteAsync("\n", cancellationToken);
                await context.Response.Body.FlushAsync(cancellationToken);
            },
            cancellationToken);

        return Results.Empty;
    }
}
