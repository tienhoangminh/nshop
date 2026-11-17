using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.IntegrationEvents;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Handlers;

public sealed class FulfillStockReservationCommandHandler(
    IInventoryTenantContext tenantContext,
    IStockBalanceRepository balances,
    IStockMovementRepository movements,
    IStockReservationRepository reservations,
    IOutboxMessageRepository outbox,
    IInventoryUnitOfWork unitOfWork)
    : InventoryHandler(tenantContext),
        IRequestHandler<FulfillStockReservationCommand, InventoryResult<StockReservation>>
{
    public async Task<InventoryResult<StockReservation>> Handle(
        FulfillStockReservationCommand command,
        CancellationToken cancellationToken)
    {
        if (!HasValidTenant)
        {
            return InvalidTenant<StockReservation>();
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var reservation = await reservations.GetForUpdateAsync(TenantId, command.ReservationId, cancellationToken);
        if (reservation is null)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.ReservationNotFound);
        }

        if (reservation.Status != StockReservationStatus.Reserved)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.InvalidReservationState);
        }

        await balances.AcquireLockAsync(
            TenantId,
            reservation.WarehouseId,
            reservation.VariantId,
            cancellationToken);
        var balance = await balances.GetForUpdateAsync(
            TenantId,
            reservation.WarehouseId,
            reservation.VariantId,
            cancellationToken);
        if (balance is null)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.StockNotFound);
        }

        var movement = balance.FulfillReservation(reservation.Quantity, reservation.Id);
        reservation.Fulfill();

        await balances.UpdateAsync(balance, cancellationToken);
        await reservations.UpdateAsync(reservation, cancellationToken);
        await movements.AddAsync(movement, cancellationToken);
        await outbox.AddAsync(
            StockReservationFulfilledIntegrationEvent.Create(
                TenantId,
                reservation.Id,
                reservation.ReservationRequestId,
                reservation.WarehouseId,
                reservation.VariantId,
                reservation.Quantity),
            cancellationToken);
        await SaveAsync(unitOfWork, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return InventoryResult<StockReservation>.Success(reservation);
    }
}
