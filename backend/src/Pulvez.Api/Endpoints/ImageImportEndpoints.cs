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
        ImageImportSelectionStore selectionStore,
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

        if (request is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["selection"] = ["Informe uma seleção de arquivos ou o caminho de uma pasta."],
            });
        }

        IReadOnlyList<string>? selectedFilePaths = null;
        string? directoryPath = null;
        long found;
        if (request.SelectionId is Guid selectionId)
        {
            if (request.DirectoryPath is not null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["selection"] = ["Informe uma seleção de arquivos ou uma pasta, não ambos."],
                });
            }

            if (!selectionStore.TryTakeSelection(selectionId, out selectedFilePaths))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["selectionId"] = ["A seleção expirou ou não está mais disponível. Selecione novamente."],
                });
            }

            found = selectedFilePaths.Count;
        }
        else
        {
            var pathError = importer.ValidateDirectory(request.DirectoryPath, out directoryPath);
            if (pathError is not null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["directoryPath"] = [pathError],
                });
            }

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
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/x-ndjson; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";

        async Task ReportProgressAsync(ImageImportProgressDto progress)
        {
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(progress, JsonOptions),
                cancellationToken);
            await context.Response.WriteAsync("\n", cancellationToken);
            await context.Response.Body.FlushAsync(cancellationToken);
        }

        if (selectedFilePaths is not null)
        {
            await importer.ImportSelectedAsync(
                operationId,
                request.ZoneId,
                selectedFilePaths,
                ReportProgressAsync,
                cancellationToken);
        }
        else
        {
            await importer.ImportAsync(
                operationId,
                request.ZoneId,
                directoryPath!,
                found,
                ReportProgressAsync,
                cancellationToken);
        }

        return Results.Empty;
    }
}
