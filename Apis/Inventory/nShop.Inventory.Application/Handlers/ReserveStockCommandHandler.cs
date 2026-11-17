using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.IntegrationEvents;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Handlers;

public sealed class ReserveStockCommandHandler(
    IInventoryTenantContext tenantContext,
    IStockBalanceRepository balances,
    IStockReservationRepository reservations,
    IOutboxMessageRepository outbox,
    IInventoryUnitOfWork unitOfWork)
    : InventoryHandler(tenantContext), IRequestHandler<ReserveStockCommand, InventoryResult<StockReservation>>
{
    public async Task<InventoryResult<StockReservation>> Handle(
        ReserveStockCommand command,
        CancellationToken cancellationToken)
    {
        if (!HasValidTenant)
        {
            return InvalidTenant<StockReservation>();
        }

        if (!InventoryQuantity.IsValid(command.Quantity) || command.Quantity <= 0)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.InvalidQuantity);
        }

        if (command.ReservationRequestId == Guid.Empty)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.InvalidReservationRequestId);
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await reservations.AcquireRequestLockAsync(TenantId, command.ReservationRequestId, cancellationToken);

        var duplicate = await reservations.GetByRequestIdAsync(
            TenantId,
            command.ReservationRequestId,
            cancellationToken);
        if (duplicate is not null)
        {
            var sameRequest = duplicate.WarehouseId == command.WarehouseId &&
                              duplicate.VariantId == command.VariantId &&
                              duplicate.Quantity == command.Quantity;
            return sameRequest
                ? InventoryResult<StockReservation>.Success(duplicate)
                : InventoryResult<StockReservation>.Failure(InventoryError.IdempotencyConflict);
        }

        await balances.AcquireLockAsync(TenantId, command.WarehouseId, command.VariantId, cancellationToken);
        var balance = await balances.GetForUpdateAsync(
            TenantId,
            command.WarehouseId,
            command.VariantId,
            cancellationToken);
        if (balance is null)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.StockNotFound);
        }

        if (command.Quantity > balance.AvailableQuantity)
        {
            return InventoryResult<StockReservation>.Failure(InventoryError.InsufficientAvailableQuantity);
        }

        balance.Reserve(command.Quantity);
        var reservation = StockReservation.Create(
            command.ReservationRequestId,
            TenantId,
            command.WarehouseId,
            command.VariantId,
            command.Quantity);

        await balances.UpdateAsync(balance, cancellationToken);
        await reservations.AddAsync(reservation, cancellationToken);
        await outbox.AddAsync(
            StockReservedIntegrationEvent.Create(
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
