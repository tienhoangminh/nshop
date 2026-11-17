using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Handlers;

public sealed class AdjustStockCommandHandler(
    IInventoryTenantContext tenantContext,
    IStockBalanceRepository balances,
    IStockMovementRepository movements,
    IInventoryOperationRequestRepository operationRequests,
    IInventoryUnitOfWork unitOfWork)
    : InventoryHandler(tenantContext), IRequestHandler<AdjustStockCommand, InventoryResult<StockBalance>>
{
    public async Task<InventoryResult<StockBalance>> Handle(
        AdjustStockCommand command,
        CancellationToken cancellationToken)
    {
        if (!HasValidTenant)
        {
            return InvalidTenant<StockBalance>();
        }

        if (!InventoryQuantity.IsValid(command.QuantityChange) || command.QuantityChange == 0)
        {
            return InventoryResult<StockBalance>.Failure(InventoryError.InvalidQuantity);
        }

        if (command.IdempotencyKey == Guid.Empty)
        {
            return InventoryResult<StockBalance>.Failure(InventoryError.InvalidIdempotencyKey);
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        const string operationType = OperationRequestFingerprint.AdjustStock;
        var requestHash = OperationRequestFingerprint.Create(
            operationType,
            OperationRequestFingerprint.GuidValue(TenantId),
            OperationRequestFingerprint.GuidValue(command.WarehouseId),
            OperationRequestFingerprint.GuidValue(command.VariantId),
            OperationRequestFingerprint.DecimalValue(command.QuantityChange),
            OperationRequestFingerprint.OptionalGuidValue(command.ReferenceId));
        await operationRequests.AcquireLockAsync(
            TenantId, operationType, command.IdempotencyKey, cancellationToken);
        var priorRequest = await operationRequests.GetAsync(
            TenantId, operationType, command.IdempotencyKey, cancellationToken);
        if (priorRequest is not null)
        {
            return priorRequest.RequestHash == requestHash
                ? InventoryResult<StockBalance>.Success(
                    OperationRequestFingerprint.RestoreBalance(priorRequest.ResultData, TenantId))
                : InventoryResult<StockBalance>.Failure(InventoryError.IdempotencyConflict);
        }

        await balances.AcquireLockAsync(TenantId, command.WarehouseId, command.VariantId, cancellationToken);
        var balance = await balances.GetForUpdateAsync(
            TenantId,
            command.WarehouseId,
            command.VariantId,
            cancellationToken);
        var isNew = balance is null;
        balance ??= StockBalance.Create(TenantId, command.WarehouseId, command.VariantId);

        if (command.QuantityChange < 0 && -command.QuantityChange > balance.AvailableQuantity)
        {
            return InventoryResult<StockBalance>.Failure(InventoryError.InsufficientAvailableQuantity);
        }

        if (!InventoryQuantity.IsValid(balance.OnHandQuantity + command.QuantityChange))
        {
            return InventoryResult<StockBalance>.Failure(InventoryError.InvalidQuantity);
        }

        var movement = balance.Adjust(command.QuantityChange, command.ReferenceId);
        if (isNew)
        {
            await balances.AddAsync(balance, cancellationToken);
        }
        else
        {
            await balances.UpdateAsync(balance, cancellationToken);
        }

        await movements.AddAsync(movement, cancellationToken);
        await operationRequests.AddAsync(new InventoryOperationRequest(
            TenantId,
            operationType,
            command.IdempotencyKey,
            requestHash,
            OperationRequestFingerprint.BalanceResult(balance),
            DateTimeOffset.UtcNow), cancellationToken);
        await SaveAsync(unitOfWork, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return InventoryResult<StockBalance>.Success(balance);
    }
}
