using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Contracts.Operations;
using Pulvez.Api.Data;
using Pulvez.Api.Domain.Entities;
using Pulvez.Api.Services;

namespace Pulvez.Api.Endpoints;

public static class OperationEndpoints
{
    public static IEndpointRouteBuilder MapOperationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/operations");
        group.MapGet("", ListAsync);
        group.MapGet("/{id:int}", GetByIdAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{id:int}", UpdateAsync);
        group.MapDelete("/{id:int}", DeleteAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var operations = await db.Operations
            .AsNoTracking()
            .OrderByDescending(operation => operation.CreatedAt)
            .ThenByDescending(operation => operation.Id)
            .Select(operation => ToResponse(operation))
            .ToListAsync(cancellationToken);

        return Results.Ok(operations);
    }

    private static async Task<IResult> GetByIdAsync(
        int id,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var operation = await db.Operations
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => ToResponse(item))
            .SingleOrDefaultAsync(cancellationToken);

        return operation is null ? Results.NotFound() : Results.Ok(operation);
    }

    private static async Task<IResult> CreateAsync(
        OperationRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var operation = new Operation
        {
            Name = request!.Name!.Trim(),
            Description = NormalizeDescription(request.Description),
        };

        db.Operations.Add(operation);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created($"/api/operations/{operation.Id}", ToResponse(operation));
    }

    private static async Task<IResult> UpdateAsync(
        int id,
        OperationRequestDto? request,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var operation = await db.Operations
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (operation is null)
        {
            return Results.NotFound();
        }

        operation.Name = request!.Name!.Trim();
        operation.Description = NormalizeDescription(request.Description);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(ToResponse(operation));
    }

    private static async Task<IResult> DeleteAsync(
        int id,
        OperationDeletionService deletionService,
        CancellationToken cancellationToken)
    {
        var deleted = await deletionService.DeleteAsync(id, cancellationToken);
        return deleted ? Results.NoContent() : Results.NotFound();
    }

    private static Dictionary<string, string[]> Validate(OperationRequestDto? request)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request?.Name))
        {
            errors["name"] = ["O nome da operação é obrigatório."];
        }
        else if (request.Name.Trim().Length > 200)
        {
            errors["name"] = ["O nome deve ter no máximo 200 caracteres."];
        }

        if (request?.Description?.Length > 2000)
        {
            errors["description"] = ["A descrição deve ter no máximo 2000 caracteres."];
        }

        return errors;
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static OperationResponseDto ToResponse(Operation operation) =>
        new(
            operation.Id,
            operation.Name,
            operation.Description,
            operation.CreatedAt,
            operation.UpdatedAt);
}
