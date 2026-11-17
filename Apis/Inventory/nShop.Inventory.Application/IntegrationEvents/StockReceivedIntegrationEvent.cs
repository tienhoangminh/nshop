using nShop.Core.IntegrationEvent;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.IntegrationEvents;

public sealed class StockReceivedIntegrationEvent : IntegrationEvent
{
    public Guid TenantId { get; }
    public Guid WarehouseId { get; }
    public Guid VariantId { get; }
    public decimal Quantity { get; }
    public Guid ReferenceId { get; }
    public Guid MovementId { get; }

    public StockReceivedIntegrationEvent(
        Guid eventId,
        DateTime timestamp,
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        Guid referenceId,
        Guid movementId)
        : base(eventId, timestamp)
    {
        InventoryQuantity.Validate(quantity, nameof(quantity));
        TenantId = tenantId;
        WarehouseId = warehouseId;
        VariantId = variantId;
        Quantity = quantity;
        ReferenceId = referenceId;
        MovementId = movementId;
    }

    public static StockReceivedIntegrationEvent Create(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        Guid referenceId,
        Guid movementId) =>
        new(Guid.NewGuid(), DateTime.UtcNow, tenantId, warehouseId, variantId, quantity, referenceId, movementId);
}
