using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Contracts.Zones;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;

namespace Pulvez.Api.Endpoints;

public static class ZoneEndpoints
{
    public static IEndpointRouteBuilder MapZoneEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/operations/{operationId:int}/zones");
        group.MapGet("", ListAsync);
        group.MapGet("/{zoneId:int}", GetByIdAsync);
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
