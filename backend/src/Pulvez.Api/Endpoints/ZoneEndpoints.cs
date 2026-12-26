using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Contracts.Images;
using Pulvez.Api.Contracts.Zones;
using Pulvez.Api.Data;

namespace Pulvez.Api.Endpoints;

public static class ZoneEndpoints
{
    private const int DefaultImagePageSize = 50;
    private const int MaximumImagePageSize = 100;
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    public static IEndpointRouteBuilder MapZoneEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/operations/{operationId:int}/zones");
        group.MapGet("", ListAsync);
        group.MapGet("/{zoneId:int}", GetByIdAsync);
        group.MapGet("/{zoneId:int}/images", ListImagesAsync);
        group.MapGet("/{zoneId:int}/images/{imageId:int}/content", GetImageContentAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{zoneId:int}", UpdateAsync);
        group.MapDelete("/{zoneId:int}", DeleteAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        int operationId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Operations.AnyAsync(operation => operation.Id == operationId, cancellationToken))
        {
            return Results.NotFound();
        }

        var zones = await db.Zones
            .AsNoTracking()
            .Where(zone => zone.OperationId == operationId)
            .OrderBy(zone => zone.CreatedAt)
            .ThenBy(zone => zone.Id)
            .Select(zone => ToResponse(zone))
            .ToListAsync(cancellationToken);

        return Results.Ok(zones);
    }

    private static async Task<IResult> GetByIdAsync(
        int operationId,
        int zoneId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var zone = await db.Zones
            .AsNoTracking()
            .Where(item => item.OperationId == operationId && item.Id == zoneId)
            .Select(item => ToResponse(item))
            .SingleOrDefaultAsync(cancellationToken);

        return zone is null ? Results.NotFound() : Results.Ok(zone);
    }

    private static async Task<IResult> ListImagesAsync(
        int operationId,
        int zoneId,
        AppDbContext db,
        int page = 1,
        int pageSize = DefaultImagePageSize,
        CancellationToken cancellationToken = default)
    {
        if (!await db.Operations.AnyAsync(
                operation => operation.Id == operationId,
                cancellationToken))
        {
            return Results.NotFound();
        }

        if (!await db.Zones.AnyAsync(
                zone => zone.Id == zoneId && zone.OperationId == operationId,
                cancellationToken))
        {
            return Results.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        if (page < 1)
        {
            errors["page"] = ["A página deve ser maior que zero."];
        }

        if (pageSize < 1 || pageSize > MaximumImagePageSize)
        {
            errors["pageSize"] = [$"O tamanho da página deve estar entre 1 e {MaximumImagePageSize}."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var imagesQuery = db.Images
            .AsNoTracking()
            .Where(image => image.OperationId == operationId && image.ZoneId == zoneId);
        var totalCount = await imagesQuery.LongCountAsync(cancellationToken);
        var offset = ((long)page - 1) * pageSize;

        var pageRows = offset > int.MaxValue
            ? []
            : await imagesQuery
                .OrderBy(image => image.CapturedAt)
                .ThenBy(image => image.Id)
                .Skip((int)offset)
                .Take(pageSize)
                .Select(image => new
                {
                    image.Id,
                    image.FileName,
                    image.FileSize,
                    image.CapturedAt,
                    image.Latitude,
                    image.Longitude,
                    image.ImportedAt,
                    image.MetadataStatus,
                })
                .ToListAsync(cancellationToken);

        var items = pageRows
            .Select(image => new ZoneImageDto(
                image.Id,
                image.FileName,
                image.FileSize,
                image.CapturedAt,
                image.Latitude,
                image.Longitude,
                image.ImportedAt,
                image.MetadataStatus.ToString()))
            .ToArray();

        return Results.Ok(new ZoneImagesPageDto(items, page, pageSize, totalCount));
    }

    private static async Task<IResult> GetImageContentAsync(
        int operationId,
        int zoneId,
        int imageId,
        AppDbContext db,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        var storedPath = await db.Images
            .AsNoTracking()
            .Where(image =>
                image.Id == imageId &&
                image.OperationId == operationId &&
                image.ZoneId == zoneId)
            .Select(image => image.FilePath)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(storedPath) || !Path.IsPathFullyQualified(storedPath))
        {
            return Results.NotFound();
        }

        string filePath;
        try
        {
            filePath = Path.GetFullPath(storedPath);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or NotSupportedException)
        {
            logger.LogWarning(
                exception,
                "Image {ImageId} has an invalid stored file path.",
                imageId);
            return Results.NotFound();
        }

        var extension = Path.GetExtension(filePath);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        FileStream? stream = null;
        var ownsStream = true;
        try
        {
            var attributes = File.GetAttributes(filePath);
            if (attributes.HasFlag(FileAttributes.Directory) ||
                attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return Results.NotFound();
            }

            stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                useAsync: true);
            var signature = new byte[JpegSignature.Length];
            await stream.ReadExactlyAsync(signature, cancellationToken);
            if (!signature.AsSpan().SequenceEqual(JpegSignature))
            {
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            }

            stream.Position = 0;
            var result = Results.File(
                stream,
                contentType: "image/jpeg",
                enableRangeProcessing: true);
            ownsStream = false;
            return result;
        }
        catch (FileNotFoundException)
        {
            return Results.NotFound();
        }
        catch (DirectoryNotFoundException)
        {
            return Results.NotFound();
        }
        catch (EndOfStreamException)
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogWarning(
                exception,
                "Image {ImageId} cannot be read.",
                imageId);
            return Results.NotFound();
        }
        catch (IOException exception)
        {
            logger.LogWarning(
                exception,
                "Image {ImageId} could not be streamed.",
                imageId);
            return Results.NotFound();
        }
        finally
        {
            if (ownsStream && stream is not null)
            {
                await stream.DisposeAsync();
            }
        }
    }

    private static async Task<IResult> CreateAsync(
        int operationId,
        ZoneRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Operations.AnyAsync(operation => operation.Id == operationId, cancellationToken))
        {
            return Results.NotFound();
        }

        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var zone = new Zone
        {
            OperationId = operationId,
            Name = request!.Name!.Trim(),
        };

        db.Zones.Add(zone);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created(
            $"/api/operations/{operationId}/zones/{zone.Id}",
            ToResponse(zone));
    }

    private static async Task<IResult> UpdateAsync(
        int operationId,
        int zoneId,
        ZoneRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var zone = await db.Zones
            .SingleOrDefaultAsync(
                item => item.OperationId == operationId && item.Id == zoneId,
                cancellationToken);
        if (zone is null)
        {
            return Results.NotFound();
        }

        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        zone.Name = request!.Name!.Trim();
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(ToResponse(zone));
    }

    private static async Task<IResult> DeleteAsync(
        int operationId,
        int zoneId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var zone = await db.Zones
            .SingleOrDefaultAsync(
                item => item.OperationId == operationId && item.Id == zoneId,
                cancellationToken);
        if (zone is null)
        {
            return Results.NotFound();
        }

        var hasLots = await db.Lots.AnyAsync(
            lot => lot.OperationId == operationId && lot.ZoneId == zoneId,
            cancellationToken);
        if (hasLots)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Zona em uso",
                detail: "Não é possível excluir uma zona que possui talhões vinculados.");
        }

        var hasImages = await db.Images.AnyAsync(
            image => image.OperationId == operationId && image.ZoneId == zoneId,
            cancellationToken);
        if (hasImages)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Zona em uso",
                detail: "Não é possível excluir uma zona que possui imagens vinculadas.");
        }

        db.Zones.Remove(zone);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.NoContent();
    }

    private static Dictionary<string, string[]> Validate(ZoneRequestDto? request)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request?.Name))
        {
            errors["name"] = ["O nome da zona é obrigatório."];
        }
        else if (request.Name.Trim().Length > 200)
        {
            errors["name"] = ["O nome deve ter no máximo 200 caracteres."];
        }

        return errors;
    }

    private static ZoneResponseDto ToResponse(Zone zone) =>
        new(zone.Id, zone.OperationId, zone.Name, zone.CreatedAt);
}
