using MediatR;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Commands;

public sealed record ReserveStockCommand(
    Guid ReservationRequestId,
    Guid WarehouseId,
    Guid VariantId,
    decimal Quantity) : IRequest<InventoryResult<StockReservation>>;
