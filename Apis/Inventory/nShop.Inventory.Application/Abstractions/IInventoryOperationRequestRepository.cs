namespace nShop.Inventory.Application.Abstractions;

public interface IInventoryOperationRequestRepository
{
    Task AcquireLockAsync(
        Guid tenantId,
        string operationType,
        Guid idempotencyKey,
        CancellationToken cancellationToken);

    Task<InventoryOperationRequest?> GetAsync(
        Guid tenantId,
        string operationType,
        Guid idempotencyKey,
        CancellationToken cancellationToken);

    Task AddAsync(InventoryOperationRequest request, CancellationToken cancellationToken);
}

public sealed record InventoryOperationRequest(
    Guid TenantId,
    string OperationType,
    Guid IdempotencyKey,
    string RequestHash,
    string ResultData,
    DateTimeOffset CreatedAt);
