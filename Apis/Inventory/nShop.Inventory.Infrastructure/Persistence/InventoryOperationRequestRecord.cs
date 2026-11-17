namespace nShop.Inventory.Infrastructure.Persistence;

public sealed class InventoryOperationRequestRecord
{
    private InventoryOperationRequestRecord()
    {
    }

    public Guid TenantId { get; private set; }
    public string OperationType { get; private set; } = string.Empty;
    public Guid IdempotencyKey { get; private set; }
    public string RequestHash { get; private set; } = string.Empty;
    public string ResultData { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }

    public static InventoryOperationRequestRecord Create(
        Guid tenantId,
        string operationType,
        Guid idempotencyKey,
        string requestHash,
        string resultData,
        DateTimeOffset createdAt) =>
        new()
        {
            TenantId = tenantId,
            OperationType = operationType,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            ResultData = resultData,
            CreatedAt = createdAt
        };
}
