using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Handlers;

public sealed class TransferStockCommandHandler(
    IInventoryTenantContext tenantContext,
    IStockBalanceRepository balances,
    IStockMovementRepository movements,
    IInventoryOperationRequestRepository operationRequests,
    IInventoryUnitOfWork unitOfWork)
    : InventoryHandler(tenantContext), IRequestHandler<TransferStockCommand, InventoryResult<StockTransferResult>>
{
    public async Task<InventoryResult<StockTransferResult>> Handle(
        TransferStockCommand command,
        CancellationToken cancellationToken)
    {
        if (!HasValidTenant)
        {
            return InvalidTenant<StockTransferResult>();
        }

        if (!InventoryQuantity.IsValid(command.Quantity) || command.Quantity <= 0)
        {
            return InventoryResult<StockTransferResult>.Failure(InventoryError.InvalidQuantity);
        }

        if (command.SourceWarehouseId == command.DestinationWarehouseId ||
            command.TransferId == Guid.Empty)
        {
            return InventoryResult<StockTransferResult>.Failure(InventoryError.InvalidTransfer);
        }

        if (command.IdempotencyKey == Guid.Empty)
        {
            return InventoryResult<StockTransferResult>.Failure(InventoryError.InvalidIdempotencyKey);
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        const string operationType = OperationRequestFingerprint.TransferStock;
        var requestHash = OperationRequestFingerprint.Create(
            operationType,
            OperationRequestFingerprint.GuidValue(TenantId),
            OperationRequestFingerprint.GuidValue(command.SourceWarehouseId),
            OperationRequestFingerprint.GuidValue(command.DestinationWarehouseId),
            OperationRequestFingerprint.GuidValue(command.VariantId),
            OperationRequestFingerprint.DecimalValue(command.Quantity),
            OperationRequestFingerprint.GuidValue(command.TransferId));
        await operationRequests.AcquireLockAsync(
            TenantId, operationType, command.IdempotencyKey, cancellationToken);
        var priorRequest = await operationRequests.GetAsync(
            TenantId, operationType, command.IdempotencyKey, cancellationToken);
        if (priorRequest is not null)
        {
            if (priorRequest.RequestHash != requestHash)
            {
                return InventoryResult<StockTransferResult>.Failure(InventoryError.IdempotencyConflict);
            }

            var originalResult = System.Text.Json.JsonSerializer.Deserialize<StockTransferResult>(priorRequest.ResultData)
                                ?? throw new InvalidOperationException("Stored idempotency result is invalid.");
            return InventoryResult<StockTransferResult>.Success(originalResult);
        }

        var firstWarehouse = command.SourceWarehouseId.CompareTo(command.DestinationWarehouseId) < 0
            ? command.SourceWarehouseId
            : command.DestinationWarehouseId;
        var secondWarehouse = firstWarehouse == command.SourceWarehouseId
            ? command.DestinationWarehouseId
            : command.SourceWarehouseId;
        await balances.AcquireLockAsync(TenantId, firstWarehouse, command.VariantId, cancellationToken);
        await balances.AcquireLockAsync(TenantId, secondWarehouse, command.VariantId, cancellationToken);

        var source = await balances.GetForUpdateAsync(
            TenantId,
            command.SourceWarehouseId,
            command.VariantId,
            cancellationToken);
        if (source is null)
        {
            return InventoryResult<StockTransferResult>.Failure(InventoryError.StockNotFound);
        }

        if (command.Quantity > source.AvailableQuantity)
        {
            return InventoryResult<StockTransferResult>.Failure(InventoryError.InsufficientAvailableQuantity);
        }

        var destination = await balances.GetForUpdateAsync(
            TenantId,
            command.DestinationWarehouseId,
            command.VariantId,
            cancellationToken);
        var destinationIsNew = destination is null;
        destination ??= StockBalance.Create(TenantId, command.DestinationWarehouseId, command.VariantId);
        if (!InventoryQuantity.IsValid(destination.OnHandQuantity + command.Quantity))
        {
            return InventoryResult<StockTransferResult>.Failure(InventoryError.InvalidQuantity);
        }

        var transferOut = source.TransferOut(command.Quantity, command.TransferId);
        var transferIn = destination.TransferIn(command.Quantity, command.TransferId);

        await balances.UpdateAsync(source, cancellationToken);
        if (destinationIsNew)
        {
            await balances.AddAsync(destination, cancellationToken);
        }
        else
        {
            await balances.UpdateAsync(destination, cancellationToken);
        }

        await movements.AddAsync(transferOut, cancellationToken);
        await movements.AddAsync(transferIn, cancellationToken);

        var result = new StockTransferResult(
            command.TransferId,
            command.SourceWarehouseId,
            command.DestinationWarehouseId);
        await operationRequests.AddAsync(new InventoryOperationRequest(
            TenantId,
            operationType,
            command.IdempotencyKey,
            requestHash,
            System.Text.Json.JsonSerializer.Serialize(result),
            DateTimeOffset.UtcNow), cancellationToken);
        await SaveAsync(unitOfWork, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return InventoryResult<StockTransferResult>.Success(result);
    }
}
