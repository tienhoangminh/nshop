using MediatR;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Commands;

public sealed record FulfillStockReservationCommand(
    Guid ReservationId) : IRequest<InventoryResult<StockReservation>>;
