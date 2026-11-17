using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Application.Queries;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Handlers;

public sealed class GetStockReservationQueryHandler(
    IInventoryTenantContext tenantContext,
    IStockReservationRepository reservations)
    : InventoryHandler(tenantContext),
        IRequestHandler<GetStockReservationQuery, InventoryResult<StockReservation>>
{
    public async Task<InventoryResult<StockReservation>> Handle(
        GetStockReservationQuery query,
        CancellationToken cancellationToken)
    {
        if (!HasValidTenant)
        {
            return InvalidTenant<StockReservation>();
        }

        var reservation = await reservations.GetAsync(TenantId, query.ReservationId, cancellationToken);
        return reservation is null
            ? InventoryResult<StockReservation>.Failure(InventoryError.ReservationNotFound)
            : InventoryResult<StockReservation>.Success(reservation);
    }
}
