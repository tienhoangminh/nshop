using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.Abstractions;

namespace nShop.Inventory.Infrastructure.Persistence.Repositories;

public sealed class InventoryOperationRequestRepository(InventoryDbContext dbContext)
    : IInventoryOperationRequestRepository
{
    public async Task AcquireLockAsync(
        Guid tenantId,
        string operationType,
        Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        var lockKey = $"{operationType}:{idempotencyKey:N}";
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({tenantId.ToString()}), hashtext({lockKey}))",
            cancellationToken);
    }

    public async Task<InventoryOperationRequest?> GetAsync(
        Guid tenantId,
        string operationType,
        Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        var request = await dbContext.InventoryOperationRequests.SingleOrDefaultAsync(
            item => item.TenantId == tenantId &&
                    item.OperationType == operationType &&
                    item.IdempotencyKey == idempotencyKey,
            cancellationToken);
        return request is null
            ? null
            : new InventoryOperationRequest(
                request.TenantId,
                request.OperationType,
                request.IdempotencyKey,
                request.RequestHash,
                request.ResultData,
                request.CreatedAt);
    }

    public async Task AddAsync(InventoryOperationRequest request, CancellationToken cancellationToken)
    {
        await dbContext.InventoryOperationRequests.AddAsync(
            InventoryOperationRequestRecord.Create(
                request.TenantId,
                request.OperationType,
                request.IdempotencyKey,
                request.RequestHash,
                request.ResultData,
                request.CreatedAt),
            cancellationToken);
    }
}
