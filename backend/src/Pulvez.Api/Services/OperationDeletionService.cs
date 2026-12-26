using Microsoft.EntityFrameworkCore;
using Pulvez.Api.Data;

namespace Pulvez.Api.Services;

public sealed class OperationDeletionService(AppDbContext db)
{
    public async Task<bool> DeleteAsync(int operationId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (!await db.Operations.AnyAsync(operation => operation.Id == operationId, cancellationToken))
        {
            return false;
        }

        await db.LotImageSelections
            .Where(selection => selection.OperationId == operationId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Images
            .Where(image => image.OperationId == operationId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Lots
            .Where(lot => lot.OperationId == operationId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Zones
            .Where(zone => zone.OperationId == operationId)
            .ExecuteDeleteAsync(cancellationToken);

        var deletedOperations = await db.Operations
            .Where(operation => operation.Id == operationId)
            .ExecuteDeleteAsync(cancellationToken);

        if (deletedOperations == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
