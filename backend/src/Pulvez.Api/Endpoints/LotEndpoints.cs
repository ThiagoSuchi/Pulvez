using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Contracts.Lots;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;

namespace Pulvez.Api.Endpoints;

public static class LotEndpoints
{
    private static readonly JsonSerializerOptions GeoJsonSerializerOptions =
        new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapLotEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/operations/{operationId:int}/lots");
        group.MapGet("", ListAsync);
        group.MapGet("/deleted", ListDeletedAsync);
        group.MapGet("/{lotId:int}", GetByIdAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{lotId:int}", UpdateAsync);
        group.MapDelete("/{lotId:int}", SoftDeleteAsync);
        group.MapPost("/{lotId:int}/restore", RestoreAsync);
        group.MapGet("/{lotId:int}/images", ListImageSelectionsAsync);
        group.MapPut("/{lotId:int}/images/{imageId:int}/selection", SetImageSelectionAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        int operationId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Operations.AnyAsync(item => item.Id == operationId, cancellationToken))
        {
            return Results.NotFound();
        }

        var lots = await db.Lots
            .AsNoTracking()
            .Where(lot => lot.OperationId == operationId && !lot.IsDeleted)
            .OrderBy(lot => lot.ZoneId)
            .ThenBy(lot => lot.Name)
            .ThenBy(lot => lot.Id)
            .Select(lot => ToResponse(lot, lot.Zone == null ? null : lot.Zone.Name))
            .ToListAsync(cancellationToken);

        return Results.Ok(lots);
    }

    private static async Task<IResult> ListDeletedAsync(
        int operationId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Operations.AnyAsync(item => item.Id == operationId, cancellationToken))
        {
            return Results.NotFound();
        }

        var lots = await db.Lots
            .AsNoTracking()
            .Where(lot => lot.OperationId == operationId && lot.IsDeleted)
            .OrderByDescending(lot => lot.DeletedAt)
            .ThenBy(lot => lot.Id)
            .Select(lot => ToResponse(lot, lot.Zone == null ? null : lot.Zone.Name))
            .ToListAsync(cancellationToken);

        return Results.Ok(lots);
    }

    private static async Task<IResult> GetByIdAsync(
        int operationId,
        int lotId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var lot = await db.Lots
            .AsNoTracking()
            .Where(item => item.OperationId == operationId && item.Id == lotId && !item.IsDeleted)
            .Select(item => ToResponse(item, item.Zone == null ? null : item.Zone.Name))
            .SingleOrDefaultAsync(cancellationToken);

        return lot is null ? Results.NotFound() : Results.Ok(lot);
    }

    private static async Task<IResult> CreateAsync(
        int operationId,
        LotRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Operations.AnyAsync(item => item.Id == operationId, cancellationToken))
        {
            return Results.NotFound();
        }

        var errors = Validate(request);
        if (request?.ZoneId is int zoneId &&
            !await db.Zones.AnyAsync(
                zone => zone.Id == zoneId && zone.OperationId == operationId,
                cancellationToken))
        {
            errors["zoneId"] = ["A zona informada não pertence a esta operação."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var lot = new Lot
        {
            OperationId = operationId,
            ZoneId = request!.ZoneId,
            Name = request.Name!.Trim(),
            Description = NormalizeDescription(request.Description),
            BoundaryGeoJson = SerializeBoundary(request.Boundary),
        };
        db.Lots.Add(lot);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created(
            $"/api/operations/{operationId}/lots/{lot.Id}",
            ToResponse(lot, await GetZoneNameAsync(db, lot.ZoneId, cancellationToken)));
    }

    private static async Task<IResult> UpdateAsync(
        int operationId,
        int lotId,
        LotRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var lot = await db.Lots.SingleOrDefaultAsync(
            item => item.OperationId == operationId && item.Id == lotId && !item.IsDeleted,
            cancellationToken);
        if (lot is null)
        {
            return Results.NotFound();
        }

        var errors = Validate(request);
        if (request?.ZoneId is int requestedZoneId &&
            !await db.Zones.AnyAsync(
                zone => zone.Id == requestedZoneId && zone.OperationId == operationId,
                cancellationToken))
        {
            errors["zoneId"] = ["A zona informada não pertence a esta operação."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        if (lot.ZoneId is not null && request!.ZoneId != lot.ZoneId)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Zona não pode ser alterada",
                detail: "A zona do talhão não pode ser alterada após sua definição.");
        }

        lot.ZoneId = request!.ZoneId;
        lot.Name = request.Name!.Trim();
        lot.Description = NormalizeDescription(request.Description);
        lot.BoundaryGeoJson = SerializeBoundary(request.Boundary);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(ToResponse(
            lot,
            await GetZoneNameAsync(db, lot.ZoneId, cancellationToken)));
    }

    private static async Task<IResult> SoftDeleteAsync(
        int operationId,
        int lotId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var lot = await db.Lots.SingleOrDefaultAsync(
            item => item.OperationId == operationId && item.Id == lotId && !item.IsDeleted,
            cancellationToken);
        if (lot is null)
        {
            return Results.NotFound();
        }

        if (lot.ZoneId is int zoneId &&
            !await db.Zones.AnyAsync(
                zone => zone.Id == zoneId && zone.OperationId == operationId,
                cancellationToken))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Zona inválida",
                detail: "A zona do talhão não pertence à operação informada.");
        }

        lot.IsDeleted = true;
        lot.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> RestoreAsync(
        int operationId,
        int lotId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var lot = await db.Lots.SingleOrDefaultAsync(
            item => item.OperationId == operationId && item.Id == lotId,
            cancellationToken);
        if (lot is null)
        {
            return Results.NotFound();
        }

        if (!lot.IsDeleted)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Talhão já ativo",
                detail: "O talhão não está excluído.");
        }

        var validZone = lot.ZoneId is null ||
            await db.Zones.AnyAsync(
                zone => zone.Id == lot.ZoneId && zone.OperationId == operationId,
                cancellationToken);
        if (!validZone)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Zona inválida",
                detail: "Não é possível restaurar o talhão porque sua zona não existe mais ou não pertence à operação.");
        }

        lot.IsDeleted = false;
        lot.DeletedAt = null;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(ToResponse(
            lot,
            await GetZoneNameAsync(db, lot.ZoneId, cancellationToken)));
    }

    private static async Task<IResult> ListImageSelectionsAsync(
        int operationId,
        int lotId,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await db.Lots.AnyAsync(
                lot => lot.Id == lotId && lot.OperationId == operationId && !lot.IsDeleted,
                cancellationToken))
        {
            return Results.NotFound();
        }

        var selections = await db.LotImageSelections
            .AsNoTracking()
            .Where(selection => selection.LotId == lotId && selection.OperationId == operationId)
            .OrderBy(selection => selection.ImageId)
            .Select(selection => new LotImageSelectionResponseDto(
                selection.LotId,
                selection.ImageId,
                selection.Image.FileName,
                selection.ZoneId,
                selection.State.ToString(),
                selection.UpdatedAt))
            .ToListAsync(cancellationToken);

        return Results.Ok(selections);
    }

    private static async Task<IResult> SetImageSelectionAsync(
        int operationId,
        int lotId,
        int imageId,
        LotImageSelectionRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var lot = await db.Lots.SingleOrDefaultAsync(
            item => item.Id == lotId && item.OperationId == operationId && !item.IsDeleted,
            cancellationToken);
        if (lot is null)
        {
            return Results.NotFound();
        }

        var image = await db.Images.SingleOrDefaultAsync(
            item => item.Id == imageId && item.OperationId == operationId,
            cancellationToken);
        if (image is null)
        {
            return Results.NotFound();
        }

        var state = request?.State switch
        {
            nameof(LotImageSelectionState.ManualIncluded) => LotImageSelectionState.ManualIncluded,
            nameof(LotImageSelectionState.ManualExcluded) => LotImageSelectionState.ManualExcluded,
            _ => (LotImageSelectionState?)null,
        };
        if (state is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["state"] = ["O estado deve ser ManualIncluded ou ManualExcluded."],
            });
        }

        if (lot.ZoneId is null || image.ZoneId != lot.ZoneId)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Fotografia de outra zona",
                detail: "O talhão e a fotografia precisam pertencer à mesma zona.");
        }

        var selection = await db.LotImageSelections.SingleOrDefaultAsync(
            item => item.LotId == lotId && item.ImageId == imageId,
            cancellationToken);
        if (selection is null)
        {
            selection = new LotImageSelection
            {
                LotId = lotId,
                ImageId = imageId,
                OperationId = operationId,
                ZoneId = lot.ZoneId.Value,
            };
            db.LotImageSelections.Add(selection);
        }

        selection.State = state.Value;
        selection.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(new LotImageSelectionResponseDto(
            selection.LotId,
            selection.ImageId,
            image.FileName,
            selection.ZoneId,
            selection.State.ToString(),
            selection.UpdatedAt));
    }

    private static Dictionary<string, string[]> Validate(LotRequestDto? request)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request?.Name))
        {
            errors["name"] = ["O nome do talhão é obrigatório."];
        }
        else if (request.Name.Trim().Length > 200)
        {
            errors["name"] = ["O nome deve ter no máximo 200 caracteres."];
        }

        if (request?.Description?.Length > 2000)
        {
            errors["description"] = ["A descrição deve ter no máximo 2000 caracteres."];
        }

        if (request?.ZoneId is null)
        {
            errors["zoneId"] = ["O talhão deve pertencer a uma zona."];
        }

        if (request?.Boundary is not null)
        {
            var boundaryError = ValidateBoundary(request.Boundary);
            if (boundaryError is not null)
            {
                errors["boundary"] = [boundaryError];
            }
        }

        return errors;
    }

    private static string? ValidateBoundary(GeoJsonPolygonDto boundary)
    {
        if (!string.Equals(boundary.Type, "Polygon", StringComparison.Ordinal))
        {
            return "A geometria deve ser do tipo Polygon.";
        }

        if (boundary.Coordinates.ValueKind != JsonValueKind.Array ||
            boundary.Coordinates.GetArrayLength() == 0)
        {
            return "O polígono deve conter ao menos um anel de coordenadas.";
        }

        foreach (var ring in boundary.Coordinates.EnumerateArray())
        {
            if (ring.ValueKind != JsonValueKind.Array || ring.GetArrayLength() < 4)
            {
                return "Cada anel deve possuir ao menos quatro posições, incluindo o fechamento.";
            }

            var positions = new List<(double Longitude, double Latitude)>();
            foreach (var position in ring.EnumerateArray())
            {
                if (position.ValueKind != JsonValueKind.Array ||
                    position.GetArrayLength() != 2)
                {
                    return "Cada posição deve conter longitude e latitude, nessa ordem.";
                }

                var coordinates = position.EnumerateArray().ToArray();
                if (!coordinates[0].TryGetDouble(out var longitude) ||
                    !coordinates[1].TryGetDouble(out var latitude) ||
                    !double.IsFinite(longitude) ||
                    !double.IsFinite(latitude) ||
                    longitude is < -180 or > 180 ||
                    latitude is < -90 or > 90)
                {
                    return "As coordenadas devem ser numéricas e estar nos limites WGS84.";
                }

                positions.Add((longitude, latitude));
            }

            if (positions[0] != positions[^1])
            {
                return "Cada anel deve terminar na mesma posição em que começou.";
            }

            if (positions.Take(positions.Count - 1).Distinct().Count() < 3)
            {
                return "Cada anel deve conter ao menos três vértices distintos.";
            }
        }

        return null;
    }

    private static string? SerializeBoundary(GeoJsonPolygonDto? boundary) =>
        boundary is null ? null : JsonSerializer.Serialize(boundary, GeoJsonSerializerOptions);

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static async Task<string?> GetZoneNameAsync(
        AppDbContext db,
        int? zoneId,
        CancellationToken cancellationToken) =>
        zoneId is null
            ? null
            : await db.Zones
                .Where(zone => zone.Id == zoneId)
                .Select(zone => zone.Name)
                .SingleOrDefaultAsync(cancellationToken);

    private static LotResponseDto ToResponse(Lot lot, string? zoneName) =>
        new(
            lot.Id,
            lot.OperationId,
            lot.ZoneId,
            zoneName,
            lot.Name,
            lot.Description,
            lot.BoundaryGeoJson is null
                ? null
                : JsonSerializer.Deserialize<GeoJsonPolygonDto>(
                    lot.BoundaryGeoJson,
                    GeoJsonSerializerOptions),
            lot.CreatedAt,
            lot.IsDeleted,
            lot.DeletedAt);
}
