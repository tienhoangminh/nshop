using nShop.Core.IntegrationEvent;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.IntegrationEvents;

public sealed class StockReservationFulfilledIntegrationEvent : IntegrationEvent
{
    public Guid TenantId { get; }
    public Guid ReservationId { get; }
    public Guid ReservationRequestId { get; }
    public Guid WarehouseId { get; }
    public Guid VariantId { get; }
    public decimal Quantity { get; }

    public StockReservationFulfilledIntegrationEvent(
        Guid eventId,
        DateTime timestamp,
        Guid tenantId,
        Guid reservationId,
        Guid reservationRequestId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity)
        : base(eventId, timestamp)
    {
        InventoryQuantity.Validate(quantity, nameof(quantity));
        TenantId = tenantId;
        ReservationId = reservationId;
        ReservationRequestId = reservationRequestId;
        WarehouseId = warehouseId;
        VariantId = variantId;
        Quantity = quantity;
    }

    public static StockReservationFulfilledIntegrationEvent Create(
        Guid tenantId,
        Guid reservationId,
        Guid reservationRequestId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity) =>
        new(Guid.NewGuid(), DateTime.UtcNow, tenantId, reservationId, reservationRequestId, warehouseId, variantId, quantity);
}
