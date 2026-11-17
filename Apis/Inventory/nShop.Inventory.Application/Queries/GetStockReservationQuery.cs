using MediatR;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Queries;

public sealed record GetStockReservationQuery(
    Guid ReservationId) : IRequest<InventoryResult<StockReservation>>;
